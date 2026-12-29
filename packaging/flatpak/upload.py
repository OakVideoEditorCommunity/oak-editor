"""Publish a signed OSTree snapshot to the dedicated public R2 bucket."""
import os
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import boto3
from botocore.config import Config
from boto3.s3.transfer import TransferConfig

bucket = "oak-flatpak"
client = boto3.client(
    "s3", endpoint_url=f"https://{os.environ['R2_ACCOUNT_ID']}.r2.cloudflarestorage.com",
    region_name="auto", config=Config(read_timeout=240, retries={"mode": "standard", "max_attempts": 5}),
)
root = Path("repo")
mime = {"oak.flatpakref": "application/vnd.flatpak.ref",
        "oak.flatpakrepo": "application/vnd.flatpak.repo"}


def upload(key):
    immutable = key.startswith(("objects/", "summaries/"))
    client.upload_file(
        str(root / key), bucket, key,
        ExtraArgs={
            "ContentType": mime.get(key, "application/octet-stream"),
            "CacheControl": "public, max-age=31536000, immutable" if immutable else "no-store",
        },
        Config=TransferConfig(multipart_threshold=5 << 20, multipart_chunksize=5 << 20,
                              max_concurrency=3),
    )


# Clients holding an older summary must still be able to fetch its objects.
# Publish mutable pointers only after all referenced content is available.
with ThreadPoolExecutor(max_workers=5) as pool:
    for subdir in ("objects", "summaries", "refs/heads"):
        keys = [p.relative_to(root).as_posix() for p in (root / subdir).rglob("*") if p.is_file()]
        if not keys:
            raise RuntimeError(f"Missing {subdir}")
        list(pool.map(upload, keys))

for key in ("config", "summary.sig", "summary", "summary.idx.sig", "summary.idx", *mime):
    upload(key)
