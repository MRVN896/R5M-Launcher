#!/usr/bin/env python3
"""Verify detached RSA-2048 SHA-256 channel metadata signatures against a public.xml file."""
from __future__ import annotations

import argparse
import hashlib
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import signing_utils as su


def main() -> None:
    ap = argparse.ArgumentParser(description="Verify RSA-2048 detached signature for hotfix/launcher/mirrors/catalog JSON")
    ap.add_argument("--payload", required=True, help="Signed manifest path (e.g. hotfix.json)")
    ap.add_argument("--sig", default="", help="Detached signature path (default: <payload>.sig)")
    ap.add_argument("--public-key", required=True, help="Path to public.xml")
    args = ap.parse_args()

    payload_p = Path(args.payload).resolve()
    sig_p = Path(args.sig).resolve() if args.sig else Path(str(payload_p) + ".sig")
    pub_xml = Path(args.public_key).resolve().read_text("utf-8")

    payload = payload_p.read_bytes()
    sig = sig_p.read_bytes()
    su.verify_bytes_rsa_sha256(payload, sig, pub_xml)
    print(f"RSA_2048_SIGNATURE_OK! payload={payload_p.name} bytes={len(payload)} sha256={hashlib.sha256(payload).hexdigest()[:16]}")


if __name__ == "__main__":
    main()
