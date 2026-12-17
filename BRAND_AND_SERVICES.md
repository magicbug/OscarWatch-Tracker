# Brand and hosted services policy

OscarWatch Tracker is open source under the [GNU Affero General Public License v3.0 or later](LICENSE.md) (AGPL-3.0-or-later). That licence governs the **source code**. It does **not** grant permission to use the **OscarWatch** name, logos, or other branding, and it does **not** grant access to **Magicbug** hosted services that the official application uses by default.

This policy is for anyone who forks the repository, ships a modified build, or redistributes binaries. Read it before you publish a derivative project.

## Brand and naming

The names **OscarWatch**, **OscarWatch Tracker**, **OscarWatch.org**, related product names in the application (for example **OscarWatch FT4**, **OscarWatch CW**, **OscarWatch Logbook**), and OscarWatch logos and visual identity are used to identify the official project maintained by Peter Goodhall (MM9SQL) and published under the [magicbug/OscarWatch-Tracker](https://github.com/magicbug/OscarWatch-Tracker) repository. We do not claim every mark is registered in every jurisdiction; regardless, **you must not imply that your fork or modified distribution is official OscarWatch**.

If you publish a fork or modified distribution of this codebase (source or binaries), you **must**:

1. **Not use “OscarWatch” (or confusingly similar spelling) in the product name, package name, installer title, repository name, domain name, social accounts, or marketing.** Choose a clearly distinct name.
2. **Not use OscarWatch logos, icons, screenshots presented as your brand, or other branding that suggests endorsement by Magicbug or the official OscarWatch project.**
3. **State plainly that your project is independent and unofficial**, for example in your README and about dialog: it is **not** affiliated with, sponsored by, or supported by Magicbug or the official OscarWatch project, unless we have agreed otherwise in writing.

Forking on GitHub for private development, or contributing changes back via pull request, is fine. This policy applies when you **distribute** software (or a network service built from it) to others under your own name.

Compliance with AGPL (including source offers for network use) is separate from this policy. You must satisfy both.

## Hosted services (not part of the licence)

The official OscarWatch application connects to infrastructure operated for the OscarWatch project. **Forks and modified distributions are not permitted to use these services.** They are provided for official builds and registered operators, not for third-party redistributions.

Unless Magicbug gives you **written permission**, you must **not** configure a derivative application to use (including default URLs, hard-coded endpoints, or settings pre-filled for operators):

### Data and catalogue feeds

| Service | Default URL (official app) |
| -------- | --------------------------- |
| TLE catalogue (GP JSON) | `https://tle.oscarwatch.org/new/satellites.json` |
| Legacy TLE bulk URL | `https://tle.oscarwatch.org/` |
| Published transponder database | `https://oscarwatch.org/satellite_database.json` |

### Website and operator content

| Service | Default URL (official app) |
| -------- | --------------------------- |
| Operator documentation | `https://oscarwatch.org/docs/` |
| Support page | `https://oscarwatch.org/support` |

### OscarWatch.org API (Bearer token)

The app uses a configurable API base URL (default `https://oscarwatch.org`) with paths including:

- `GET /api/v1/me` (token check)
- `GET /api/v1/satellite-status` and `POST /api/v1/satellite-status/reports` (community satellite mode reporting)
- `POST /api/v1/spots` (decoded station spots)
- `POST /api/v1/sstv/pictures` (shared SSTV pictures)
- `GET` / `POST` under `/api/v1/uhm/` (You Heard Me: heard reports, match, active stations, status)

Derivative software must not send traffic to these endpoints on OscarWatch infrastructure, and must not encourage operators to paste official API tokens into unofficial builds.

### Official release checks

The official application can check for updates via the GitHub Releases API for `magicbug/OscarWatch-Tracker`. A derivative must **not** present those releases as updates for your own build. Point update checks at **your** repository and release artefacts, or disable the feature.

## What you should do instead

1. **Hosted data:** Point TLE and transponder settings at sources you operate, or at public third-party feeds (for example AMSAT or Celestrak) where licence terms allow. The codebase already supports custom TLE URLs and local files.
2. **Help and support:** Host your own documentation, or link to upstream AGPL source docs only in ways that do not suggest your build is official OscarWatch.
3. **Community features:** Remove or disable OscarWatch.org API integrations (satellite status, spots, SSTV sharing, UHM, and related settings), or rewire them to **your** backend if you run one.
4. **Branding:** Rename the application and replace icons and about text so operators can tell your distribution apart.

Shipping a build that still defaults to OscarWatch URLs or branding is not acceptable, even if operators can change settings manually.

## Questions

For permission requests or clarification about this policy, use the official support channel linked from [oscarwatch.org/support](https://oscarwatch.org/support). This document is not legal advice.

---

Copyright © 2026 Peter Goodhall (MM9SQL). See [LICENSE.md](LICENSE.md) for software licensing terms.