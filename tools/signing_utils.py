#!/usr/bin/env python3
"""Shared RSA-2048 (.NET XML <-> PKCS#1/PKCS#8 PEM) key & signature utilities (Python stdlib + .NET/OpenSSL)."""
from __future__ import annotations

import base64
import hashlib
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

TRANSIENT_SSH = (
    "Connection closed", "Connection reset", "timed out", "MaxStartups",
    "kex_exchange_identification", "banner exchange", "Broken pipe", "Operation timed out",
)
UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"


def _der_len(n: int) -> bytes:
    if n < 0x80:
        return bytes([n])
    b = n.to_bytes((n.bit_length() + 7) // 8, "big")
    return bytes([0x80 | len(b)]) + b


def _der_tlv(tag: int, body: bytes) -> bytes:
    return bytes([tag]) + _der_len(len(body)) + body


def _der_int(val: int) -> bytes:
    if val == 0:
        return b"\x02\x01\x00"
    b = val.to_bytes((val.bit_length() + 7) // 8, "big")
    if b[0] & 0x80:
        b = b"\x00" + b
    return _der_tlv(0x02, b)


def _der_read(buf: bytes, off: int) -> tuple[int, bytes, int]:
    tag = buf[off]
    off += 1
    lb = buf[off]
    off += 1
    if lb < 0x80:
        ln = lb
    else:
        cnt = lb & 0x7F
        ln = int.from_bytes(buf[off:off + cnt], "big")
        off += cnt
    return tag, buf[off:off + ln], off + ln


def _b64_to_int(s: str) -> int:
    return int.from_bytes(base64.b64decode(s.strip()), "big")


def _int_to_b64(val: int, min_bytes: int = 0) -> str:
    n = max(min_bytes, (val.bit_length() + 7) // 8 or 1)
    return base64.b64encode(val.to_bytes(n, "big")).decode("ascii")


def pem_private_to_xml(pem_text: str) -> str:
    pem_begin = "-----" + "BEGIN "
    pem_end = "-----" + "END "
    m = re.search(rf"{pem_begin}(RSA )?PRIVATE KEY-----\s*(.*?)\s*{pem_end}\1?PRIVATE KEY-----", pem_text, re.S)
    if not m:
        raise ValueError("Invalid RSA private PEM format.")
    der = base64.b64decode(re.sub(r"\s+", "", m.group(2)))
    tag, seq, _ = _der_read(der, 0)
    assert tag == 0x30
    # Unwrap PKCS#8 if wrapped
    t0, _v0, pos = _der_read(seq, 0)
    assert t0 == 0x02
    t1, v1, pos2 = _der_read(seq, pos)
    if t1 == 0x30:
        # PKCS#8 PrivateKeyInfo -> OCTET STRING holds PKCS#1 RSAPrivateKey
        t2, pkcs1_der, _ = _der_read(seq, pos2)
        assert t2 == 0x04
        _, seq, _ = _der_read(pkcs1_der, 0)
        _, _, pos = _der_read(seq, 0)
    else:
        pos = pos
    vals = []
    while len(vals) < 8:
        t, v, pos = _der_read(seq, pos)
        assert t == 0x02
        vals.append(int.from_bytes(v, "big"))
    n, e, d, p, q, dp, dq, iq = vals
    klen = (n.bit_length() + 7) // 8
    hlen = klen // 2
    return (
        "<RSAKeyValue>"
        f"<Modulus>{_int_to_b64(n, klen)}</Modulus>"
        f"<Exponent>{_int_to_b64(e)}</Exponent>"
        f"<P>{_int_to_b64(p, hlen)}</P>"
        f"<Q>{_int_to_b64(q, hlen)}</Q>"
        f"<DP>{_int_to_b64(dp, hlen)}</DP>"
        f"<DQ>{_int_to_b64(dq, hlen)}</DQ>"
        f"<InverseQ>{_int_to_b64(iq, hlen)}</InverseQ>"
        f"<D>{_int_to_b64(d, klen)}</D>"
        "</RSAKeyValue>"
    )


def xml_private_to_pkcs8_pem(xml_text: str) -> str:
    root = ET.fromstring(xml_text.strip())
    need = ("Modulus", "Exponent", "D", "P", "Q", "DP", "DQ", "InverseQ")
    nums = {k: _b64_to_int(root.findtext(k) or "") for k in need}
    pkcs1 = _der_tlv(0x30, b"".join([
        _der_int(0),
        _der_int(nums["Modulus"]),
        _der_int(nums["Exponent"]),
        _der_int(nums["D"]),
        _der_int(nums["P"]),
        _der_int(nums["Q"]),
        _der_int(nums["DP"]),
        _der_int(nums["DQ"]),
        _der_int(nums["InverseQ"]),
    ]))
    # PKCS#8 rsaEncryption OID 1.2.840.113549.1.1.1 + NULL
    alg_id = bytes.fromhex("300d06092a864886f70d0101010500")
    pkcs8 = _der_tlv(0x30, _der_int(0) + alg_id + _der_tlv(0x04, pkcs1))
    b64 = base64.encodebytes(pkcs8).decode("ascii").replace("\n", "")
    lines = [b64[i:i + 64] for i in range(0, len(b64), 64)]
    pem_tag = "PRIVATE " + "KEY"
    return f"-----BEGIN {pem_tag}-----\n" + "\n".join(lines) + f"\n-----END {pem_tag}-----\n"


def resolve_signing_key_xml(key_arg: str | None) -> str:
    """Resolve private key material from CLI path or env vars into .NET RSAKeyValue XML."""
    raw = ""
    if key_arg:
        raw = Path(key_arg).expanduser().resolve().read_text("utf-8")
    elif os.environ.get("R5M_SIGN_KEY_XML"):
        raw = os.environ["R5M_SIGN_KEY_XML"]
    elif os.environ.get("R5M_SIGNING_PRIVATE_KEY_PEM"):
        raw = os.environ["R5M_SIGNING_PRIVATE_KEY_PEM"]
    elif os.environ.get("R5M_SIGN_KEY_PATH"):
        raw = Path(os.environ["R5M_SIGN_KEY_PATH"]).expanduser().resolve().read_text("utf-8")
    else:
        raise ValueError("No signing key provided: pass --key or set R5M_SIGN_KEY_PATH / R5M_SIGNING_PRIVATE_KEY_PEM.")
    raw = raw.strip()
    if raw.startswith("-----" + "BEGIN "):
        return pem_private_to_xml(raw)
    if "<RSAKeyValue>" in raw:
        return raw
    raise ValueError("Unsupported private key format (expected PEM or .NET RSAKeyValue XML).")


def extract_public_xml(xml_text: str) -> str:
    root = ET.fromstring(xml_text.strip())
    mod = (root.findtext("Modulus") or "").strip()
    exp = (root.findtext("Exponent") or "").strip()
    if not mod or not exp:
        raise ValueError("RSA XML missing Modulus or Exponent.")
    return f"<RSAKeyValue><Modulus>{mod}</Modulus><Exponent>{exp}</Exponent></RSAKeyValue>"


def sign_bytes_rsa_sha256(payload: bytes, key_xml: str) -> bytes:
    if sys.platform == "win32":
        with tempfile.TemporaryDirectory(prefix="r5m_sign_") as tmp:
            tp = Path(tmp)
            in_p, key_p, out_p, ps_p = tp / "in.bin", tp / "key.xml", tp / "out.sig", tp / "sign.ps1"
            in_p.write_bytes(payload)
            key_p.write_text(key_xml, encoding="utf-8")
            ps_p.write_text(
                "$ErrorActionPreference='Stop'\n"
                "$xml = [IO.File]::ReadAllText($args[0], [Text.Encoding]::UTF8)\n"
                "$data = [IO.File]::ReadAllBytes($args[1])\n"
                "$csp = New-Object System.Security.Cryptography.CspParameters(24)\n"
                "$csp.Flags = [System.Security.Cryptography.CspProviderFlags]::CreateEphemeralKey\n"
                "$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider($csp)\n"
                "try {\n"
                "  $rsa.FromXmlString($xml)\n"
                "  if ($rsa.KeySize -lt 2048) { throw 'RSA key must be >= 2048 bits.' }\n"
                "  $sig = $rsa.SignData($data, [System.Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'))\n"
                "  [IO.File]::WriteAllText($args[2], [Convert]::ToBase64String($sig) + \"`n\", (New-Object Text.UTF8Encoding($false)))\n"
                "} finally { $rsa.Dispose() }\n",
                encoding="utf-8",
            )
            p = subprocess.run(
                ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ps_p),
                 str(key_p), str(in_p), str(out_p)],
                stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=120,
            )
            if p.returncode != 0:
                raise RuntimeError(f"RSA signing failed: {p.stdout}\n{p.stderr}")
            return out_p.read_bytes()

    openssl = shutil.which("openssl")
    if not openssl:
        raise RuntimeError("Windows PowerShell or OpenSSL is required for signing.")
    pem = xml_private_to_pkcs8_pem(key_xml)
    with tempfile.TemporaryDirectory(prefix="r5m_sign_") as tmp:
        tp = Path(tmp)
        kp, ip, sp = tp / "k.pem", tp / "in.bin", tp / "sig.bin"
        kp.write_text(pem, encoding="utf-8")
        os.chmod(kp, 0o600)
        ip.write_bytes(payload)
        subprocess.run([openssl, "dgst", "-sha256", "-sign", str(kp), "-out", str(sp), str(ip)], check=True)
        return (base64.b64encode(sp.read_bytes()).decode("ascii") + "\n").encode("utf-8")


def verify_bytes_rsa_sha256(payload: bytes, sig_bytes: bytes, public_xml: str) -> None:
    pub_only = extract_public_xml(public_xml)
    if sys.platform == "win32":
        with tempfile.TemporaryDirectory(prefix="r5m_vfy_") as tmp:
            tp = Path(tmp)
            in_p, sig_p, key_p, ps_p = tp / "in.bin", tp / "in.sig", tp / "pub.xml", tp / "verify.ps1"
            in_p.write_bytes(payload)
            sig_p.write_bytes(sig_bytes)
            key_p.write_text(pub_only, encoding="utf-8")
            ps_p.write_text(
                "$ErrorActionPreference='Stop'\n"
                "$xml = [IO.File]::ReadAllText($args[0], [Text.Encoding]::UTF8)\n"
                "$data = [IO.File]::ReadAllBytes($args[1])\n"
                "$sig = [Convert]::FromBase64String(([IO.File]::ReadAllText($args[2], [Text.Encoding]::UTF8)).Trim())\n"
                "$csp = New-Object System.Security.Cryptography.CspParameters(24)\n"
                "$csp.Flags = [System.Security.Cryptography.CspProviderFlags]::CreateEphemeralKey\n"
                "$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider($csp)\n"
                "try {\n"
                "  $rsa.FromXmlString($xml)\n"
                "  $ok = $rsa.VerifyData($data, [System.Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'), $sig)\n"
                "  if (-not $ok) { throw 'RSA_SIGNATURE_INVALID' }\n"
                "} finally { $rsa.Dispose() }\n",
                encoding="utf-8",
            )
            p = subprocess.run(
                ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ps_p),
                 str(key_p), str(in_p), str(sig_p)],
                stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=120,
            )
            if p.returncode != 0:
                raise RuntimeError(f"RSA verification failed: {p.stdout}\n{p.stderr}")
        return

    # Pure-Python RSA PKCS#1 v1.5 SHA-256 verification for POSIX runners
    root = ET.fromstring(pub_only)
    n = _b64_to_int(root.findtext("Modulus") or "")
    e = _b64_to_int(root.findtext("Exponent") or "")
    k = (n.bit_length() + 7) // 8
    sig_raw = base64.b64decode(sig_bytes.decode("ascii").strip())
    if len(sig_raw) != k:
        raise RuntimeError("RSA signature length mismatch.")
    em = pow(int.from_bytes(sig_raw, "big"), e, n).to_bytes(k, "big")
    digest_info = bytes.fromhex("3031300d060960864801650304020105000420") + hashlib.sha256(payload).digest()
    ps_len = k - len(digest_info) - 3
    if ps_len < 8 or em != (b"\x00\x01" + (b"\xff" * ps_len) + b"\x00" + digest_info):
        raise RuntimeError("RSA_SIGNATURE_INVALID")


def copy_physical_no_hardlink(src: Path, dst: Path) -> None:
    dst.parent.mkdir(parents=True, exist_ok=True)
    if dst.exists() or dst.is_symlink():
        dst.unlink()
    shutil.copy2(src, dst)
    if dst.stat().st_nlink != 1:
        raise RuntimeError(f"Hardlink detected after copy: {dst}")


def ssh_target(host: str, user: str) -> str:
    if "@" in host:
        return host
    return f"{user}@{host}" if user else host


def ssh_opts(ssh_key: str) -> list[str]:
    opts = [
        "-o", "IdentitiesOnly=yes",
        "-o", "BatchMode=yes",
        "-o", "ConnectTimeout=10",
        "-o", "StrictHostKeyChecking=accept-new",
    ]
    known_hosts = os.environ.get("R5M_SSH_KNOWN_HOSTS", "").strip()
    if known_hosts:
        opts.extend(["-o", f"UserKnownHostsFile={os.path.expanduser(known_hosts)}"])
    if ssh_key:
        opts = ["-i", os.path.expanduser(ssh_key)] + opts
    return opts


def scp_run_retry(target: str, ssh_key: str, src_file: Path, dest_remote: str,
                  timeout: int = 180, retries: int = 8) -> None:
    last_err = ""
    for attempt in range(1, retries + 1):
        try:
            p = subprocess.run(
                ["scp", *ssh_opts(ssh_key), str(src_file), f"{target}:{dest_remote}"],
                stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=timeout,
            )
            if p.returncode == 0:
                return
            last_err = f"rc={p.returncode} out={p.stdout}\nerr={p.stderr}"
        except subprocess.TimeoutExpired as ex:
            last_err = f"timeout after {timeout}s: {ex}"
        if attempt < retries and (any(k in last_err for k in TRANSIENT_SSH) or "timeout" in last_err.lower()):
            time.sleep(min(20, 2 * attempt))
            continue
        break
    raise RuntimeError(f"SCP {src_file} -> {dest_remote} failed after {retries} attempts: {last_err}")


def ssh_run_retry(target: str, ssh_key: str, cmd: str, stdin_bytes: bytes | None = None,
                  timeout: int = 180, retries: int = 8) -> str:
    last_err = ""
    for attempt in range(1, retries + 1):
        try:
            p = subprocess.run(["ssh", *ssh_opts(ssh_key), target, cmd],
                               input=stdin_bytes, capture_output=True, timeout=timeout)
            if p.returncode == 0:
                return p.stdout.decode("utf-8", "replace")
            last_err = f"rc={p.returncode} out={p.stdout.decode('utf-8', 'replace')}\nerr={p.stderr.decode('utf-8', 'replace')}"
        except subprocess.TimeoutExpired as ex:
            last_err = f"timeout after {timeout}s: {ex}"
        if attempt < retries and (any(k in last_err for k in TRANSIENT_SSH) or "timeout" in last_err.lower()):
            time.sleep(min(20, 2 * attempt))
            continue
        break
    raise RuntimeError(f"SSH failed after {retries} attempts: {last_err}")


def upsert_sqlite_channel_file(target: str, ssh_key: str, db_path: str,
                               channel: str, rel_path: str, mime: str, content: bytes) -> None:
    remote_script = (
        "python3 -c 'import base64, hashlib, sqlite3, sys, time; "
        "db, ch, rp, mime = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]; "
        "data = sys.stdin.buffer.read(); "
        "sha = hashlib.sha256(data).hexdigest(); "
        "b64 = base64.b64encode(data).decode(\"ascii\"); "
        "now = int(time.time()); "
        "conn = sqlite3.connect(db); "
        "conn.execute(\"INSERT INTO channel_files (channel, path, mime, sha256, size, data_b64, updated_at) "
        "VALUES (?, ?, ?, ?, ?, ?, ?) "
        "ON CONFLICT(channel, path) DO UPDATE SET mime=excluded.mime, sha256=excluded.sha256, "
        "size=excluded.size, data_b64=excluded.data_b64, updated_at=excluded.updated_at\", "
        "(ch, rp, mime, sha, len(data), b64, now)); "
        "conn.commit(); print(\"UPSERT_OK\", ch, rp, len(data), sha[:16])' "
        f"'{db_path}' '{channel}' '{rel_path}' '{mime}'"
    )
    print(ssh_run_retry(target, ssh_key, remote_script, stdin_bytes=content).strip(), flush=True)


def http_get_bytes(url: str, timeout: int = 30) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": UA})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return resp.read()
