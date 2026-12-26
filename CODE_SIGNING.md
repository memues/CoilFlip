# Code signing policy

**Status.** Both Windows executables in the local v1.7.0-preview.2 build and earlier releases are unsigned. No SignPath Foundation certificate has been issued for CoilFlip. A matching checksum verifies file integrity but cannot establish the publisher's identity.

For approved releases signed through the Foundation, the attribution will be “Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).”

## Responsibilities

| Role | Maintainer |
| --- | --- |
| Committer and reviewer of external contributions | [memues](https://github.com/memues) |
| Release and signing approver | [memues](https://github.com/memues) |

Maintainers must use multifactor authentication for GitHub and SignPath. The maintainer reviews outside changes before merging and approves each production signing request manually.

## Scope

1. The [Windows workflow](.github/workflows/signpath.yml) builds the public main branch on GitHub-hosted runners and runs the automated tests.
2. The [artifact configuration](.signpath/artifact-configuration.xml) selects only `CoilFlip.exe` and `coilflip-cli.exe`. Both must identify CoilFlip as the product and carry the same source version. The signing job uses the GitHub build artifact.
3. Before approval, the maintainer checks the source revision, workflow, test results and files. Both signatures and timestamps must verify before packaging. Signed releases must include new checksums computed after signing.

The workflow stays disabled until the project and its policy are configured in SignPath. The release page will identify any signed build. Verify the publisher and signature in Windows file properties before relying on a signature.

## Privacy

CoilFlip sends no data to network services unless requested by the user. See the [privacy policy](PRIVACY.md) for local storage, optional FFmpeg streaming and external links.
