# Oak desktop links and startup updates

Both **Report a Bug** and **Send Feedback** open [the issue form](https://www.oakvideoeditor.org/bug-report). The source-code link in About remains separate.

## Release API

The editor sends one anonymous HTTPS GET when startup checks are enabled.

- Stable builds request `https://www.oakvideoeditor.org/api/v1/update/latest`.
- Prerelease builds request `https://www.oakvideoeditor.org/api/v1/update/latest?channel=preview`.

Serve the newest stable version by default. For `channel=preview`, return the highest version across stable and prerelease builds, including a final release that supersedes an RC. Include the query string in the cache key. Compare versions numerically, for example `0.6.0-beta-rc2 < 0.6.0-beta-rc10 < 0.6.0`. Older servers can ignore the query and return the stable release.

Respond directly with HTTP 200 and UTF-8 `application/json`. No authentication, cookies, request body or client version are required. Example preview response for testing only:

```json
{
  "version": "v0.6.0-beta-rc2",
  "notes": "改进了白平衡和 AI 批量剪辑。",
  "is_prerelease": true
}
```

- `version` is required. Use a semantic version string with an optional leading `v`. Keep the prerelease suffix in the string.
- `notes` is optional plain text. Use an empty string or omit it if unavailable.
- `is_prerelease` is an optional boolean. Keep it consistent with the version suffix. Set it to `false` for a final release.
- Extra fields such as `tag_name`, `published_at` and `download_url` are ignored. The download button opens [Oak Downloads](https://www.oakvideoeditor.org/download).

Return HTTP 204 with no body if there is no release for that channel. The client suppresses notices for equal or older versions, errors and invalid data. The startup request times out after five seconds and accepts responses up to 1 MiB. It does not follow redirects or install anything.
