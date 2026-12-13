"""Verify dispatch pins before starting any installation. Never run images by tag."""

import hashlib
import json
import os
import re
import subprocess
from urllib.request import Request, urlopen


REPOSITORY = "Tjeerd-menno/open-identity-stack"
IMAGES = {"RC_API": "api", "RC_MIGRATOR": "db-migrator", "RC_WEB": "management-web"}


def verify_release(tag, zip_hash):
    name = f"open-identity-stack-api-win-x64-{tag}.zip"
    release = json.loads(subprocess.check_output(
        ["gh", "release", "view", tag, "-R", REPOSITORY, "--json", "tagName,isDraft,isPrerelease,assets"],
        text=True,
    ))
    if release["tagName"] != tag or release["isDraft"] or not release["isPrerelease"]:
        raise ValueError("Expected the selected published GitHub prerelease")
    assets = [asset["digest"] for asset in release["assets"] if asset["name"] == name]
    if assets != ["sha256:" + zip_hash]:
        raise ValueError("Windows ZIP pin does not match the GitHub asset digest")
    checksum = subprocess.check_output(
        ["gh", "release", "download", tag, "-R", REPOSITORY, "-p", name + ".sha256", "-O", "-"],
        text=True,
    ).split()
    if len(checksum) != 2 or checksum[0].lower() != zip_hash or checksum[1] != name:
        raise ValueError("Windows ZIP pin does not match the published checksum and filename")


def index_digest(repo, tag):
    with urlopen(f"https://ghcr.io/token?service=ghcr.io&scope=repository:{repo}:pull", timeout=30) as response:
        token = json.load(response)["token"]
    request = Request(f"https://ghcr.io/v2/{repo}/manifests/{tag}", headers={
        "Authorization": f"Bearer {token}",
        "Accept": "application/vnd.oci.image.index.v1+json,application/vnd.docker.distribution.manifest.list.v2+json",
    })
    with urlopen(request, timeout=30) as response:
        return "sha256:" + hashlib.sha256(response.read()).hexdigest()


def main():
    tag = os.environ["RELEASE_TAG"]
    zip_hash = os.environ["ZIP_SHA256"].lower()
    if not re.fullmatch(r"v[0-9]+\.[0-9]+\.[0-9]+-rc\.[0-9]+", tag):
        raise ValueError("Expected a vMAJOR.MINOR.PATCH-rc.N tag")
    if not re.fullmatch(r"[0-9a-f]{64}", zip_hash):
        raise ValueError("Invalid Windows ZIP SHA-256")
    for key, component in IMAGES.items():
        prefix = f"ghcr.io/{REPOSITORY.lower()}-{component}@sha256:"
        if not re.fullmatch(re.escape(prefix) + r"[0-9a-f]{64}", os.environ[key]):
            raise ValueError(f"Invalid digest-qualified image for {key}")

    verify_release(tag, zip_hash)
    for key, component in IMAGES.items():
        repo = f"{REPOSITORY.lower()}-{component}"
        if os.environ[key] != f"ghcr.io/{repo}@{index_digest(repo, tag)}":
            raise ValueError(f"{key} pin does not match the published index for {tag}")
        print(f"Verified {tag} {os.environ[key]}")
    print(f"Verified {tag} Windows ZIP pin {zip_hash}")


if __name__ == "__main__":
    main()
