# Code signing policy

**Vesper v1 is unsigned.** Signing through SignPath Foundation requires approval. Check the [release notes](https://github.com/SMWLucasO/Vesper/releases) for the status of each download.

For releases signed under this policy, the signing credit is

> Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/)

## Who can sign

| Role | Maintainer | Responsibility |
| --- | --- | --- |
| Author and committer | [Lucas Ouwens](https://github.com/SMWLucasO) | Maintain the source code and release workflow. |
| Reviewer | [Lucas Ouwens](https://github.com/SMWLucasO) | Review every contribution from outside the committer team before merging. |
| Signing approver | [Lucas Ouwens](https://github.com/SMWLucasO) | Check the tag, commit, build and requested files before manually approving each signing request. |

All team members must use multi-factor authentication on GitHub and SignPath. The build account can submit requests only. A maintainer must approve them in SignPath.

## What the signature covers

Only the Vesper application and its Windows installer built from this [public repository](https://github.com/SMWLucasO/Vesper) on GitHub-hosted runners qualify. Both must identify the product as Vesper and carry the Windows version derived from the same tag. We include [third-party software](Release.md#bundled-software) under its own licenses and leave its signatures intact.

For a signed release, Windows must show a valid digital signature from **SignPath Foundation**. If the signature is missing or invalid on a download advertised as signed, do not run it. Follow the [verification guide](Release.md#verify-a-download) and [report the issue](https://github.com/SMWLucasO/Vesper/issues).

[Privacy policy](Privacy.md) · [Uninstall Vesper](Release.md#install-or-update) · [Foundation terms](https://signpath.org/terms)
