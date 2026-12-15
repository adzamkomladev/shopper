#!/usr/bin/env bash
set -euo pipefail
version=${TAG#v}
bucket=shopper-releases

# The cf single PUT endpoint caps uploads at 300 MB and encodes slashes in object keys.
# Ask cf for temporary access to this tag only, then stream the files with multipart support.
credentials=$(vp -C apps/edge exec cf r2 temporary-credentials create --bucket "$bucket" \
  --parent-access-key-id "$R2_PARENT_KEY_ID" --permission object-read-write \
  --prefixes "$TAG/" --ttl-seconds 1800)
AWS_ACCESS_KEY_ID=$(jq -er '(.result // .).accessKeyId' <<<"$credentials")
AWS_SECRET_ACCESS_KEY=$(jq -er '(.result // .).secretAccessKey' <<<"$credentials")
AWS_SESSION_TOKEN=$(jq -er '(.result // .).sessionToken' <<<"$credentials")
export AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_SESSION_TOKEN
export AWS_REQUEST_CHECKSUM_CALCULATION=when_required

for name in "shopper-box-installer-$version.run" "shopper-box-update-$version.tgz" \
  "shopper-box-image-$version.tar" compose.yml .env.example init.sh; do
  file="$PWD/apps/box/dist/$name"
  key="$TAG/$name"
  test -s "$file"
  aws s3 cp "$file" "s3://$bucket/$key" \
    --endpoint-url "https://${CLOUDFLARE_ACCOUNT_ID}.r2.cloudflarestorage.com" \
    --region auto --content-type application/octet-stream --no-progress
done
