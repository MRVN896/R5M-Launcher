#!/usr/bin/env python3
"""
Generate an offline RSA-2048 signing keypair for R5M Launcher channels.

Outputs:
  - private.xml (offline .NET RSAKeyValue private key - NEVER commit!)
  - private.pem (offline PKCS#8 PEM private key for CI secrets like R5M_SIGNING_PRIVATE_KEY_PEM)
  - public.xml  (.NET RSAKeyValue public key to embed via `build.ps1 -PublicKeyFile`)
"""
from __future__ import annotations

import argparse
import hashlib
import os
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import signing_utils as su


def _inside_git_repo(path: Path) -> bool:
    for parent in (path, *path.parents):
        if (parent / ".git").exists():
            return True
    return False


def generate_keypair_xml(bits: int = 2048) -> str:
    if bits < 2048:
        raise ValueError("RSA key size must be >= 2048 bits.")
    if sys.platform == "win32":
        with tempfile.TemporaryDirectory(prefix="r5m_genkey_") as tmp:
            ps_p = Path(tmp) / "gen.ps1"
            out_p = Path(tmp) / "priv.xml"
            ps_p.write_text(
                "$ErrorActionPreference='Stop'\n"
                "$csp = New-Object System.Security.Cryptography.CspParameters(24)\n"
                "$csp.Flags = [System.Security.Cryptography.CspProviderFlags]::CreateEphemeralKey\n"
                "$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider([int]$args[0], $csp)\n"
                "try {\n"
                "  [IO.File]::WriteAllText($args[1], $rsa.ToXmlString($true), (New-Object Text.UTF8Encoding($false)))\n"
                "} finally { $rsa.Dispose() }\n",
                encoding="utf-8",
            )
            p = subprocess.run(
                ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ps_p), str(bits), str(out_p)],
                stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=60,
            )
            if p.returncode != 0:
                raise RuntimeError(f"Key generation failed: {p.stdout}\n{p.stderr}")
            return out_p.read_text("utf-8").strip()

    with tempfile.TemporaryDirectory(prefix="r5m_genkey_") as tmp:
        pem_p = Path(tmp) / "priv.pem"
        subprocess.run(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", f"rsa_keygen_bits:{bits}",
                        "-out", str(pem_p)], check=True)
        return su.pem_private_to_xml(pem_p.read_text("utf-8"))


def main() -> None:
    ap = argparse.ArgumentParser(description="Generate offline RSA-2048 signing keypair for R5M channels")
    ap.add_argument("--out-dir", required=True, help="Output directory outside any git working tree")
    ap.add_argument("--bits", type=int, default=2048, help="RSA key size (default: 2048, minimum 2048)")
    ap.add_argument("--force", action="store_true", help="Allow writing inside a git tree or overwriting existing files")
    args = ap.parse_args()

    out_dir = Path(args.out_dir).expanduser().resolve()
    if not args.force and _inside_git_repo(out_dir):
        raise RuntimeError(f"Refusing to write private keys inside a git repository: {out_dir}")
    out_dir.mkdir(parents=True, exist_ok=True)

    priv_xml_p = out_dir / "private.xml"
    priv_pem_p = out_dir / "private.pem"
    pub_xml_p = out_dir / "public.xml"
    for p in (priv_xml_p, priv_pem_p, pub_xml_p):
        if p.exists() and not args.force:
            raise FileExistsError(f"Key file already exists (pass --force to overwrite): {p}")

    priv_xml = generate_keypair_xml(args.bits)
    pub_xml = su.extract_public_xml(priv_xml)
    priv_pem = su.xml_private_to_pkcs8_pem(priv_xml)

    priv_xml_p.write_text(priv_xml, encoding="utf-8")
    priv_pem_p.write_text(priv_pem, encoding="utf-8")
    pub_xml_p.write_text(pub_xml, encoding="utf-8")
    if os.name != "nt":
        os.chmod(priv_xml_p, 0o600)
        os.chmod(priv_pem_p, 0o600)

    fp = hashlib.sha256(pub_xml.encode("utf-8")).hexdigest().upper()
    print(f"GENERATED_KEYPAIR_OK! bits={args.bits}")
    print(f"  public.xml  : {pub_xml_p}  (SHA-256: {fp})")
    print(f"  private.xml : {priv_xml_p}  (OFFLINE ONLY)")
    print(f"  private.pem : {priv_pem_p}  (OFFLINE / GitHub Secret R5M_SIGNING_PRIVATE_KEY_PEM)")
    print("\nNext steps:")
    print(f'  1. Build launcher with your public key: .\\build.ps1 -OutputDirectory "<out>" -PublicKeyFile "{pub_xml_p}" -DefaultSource "https://<your-domain>/channel/v1/catalog.json"')
    print("  2. Keep private.xml / private.pem strictly offline or in GitHub Secrets; NEVER commit them.")


if __name__ == "__main__":
    main()
