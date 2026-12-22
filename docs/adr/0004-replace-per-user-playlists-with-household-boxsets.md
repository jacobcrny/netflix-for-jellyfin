# Replace per-user Recommendation Playlists with household Recommendation Collection BoxSets

Date: 2026-12-22

## Status

Accepted. Decided with the maintainer in the per-Genre Recommendation Collections design review behind issue #45, whose sign-off record covers all of its implementation decisions.

**Supersedes ADR 0002's core artifact choice**: recommendations go back to BoxSets rather than per-user playlists, which includes overturning ADR 0002's no-username-prefix rule (that rule rested on the artifact being private to its owner; BoxSets are not). The rest of ADR 0002 carries over unchanged: **User-Watched** semantics, per-user targeting of every active user with playback history, per-user eligibility and the rating-bar waiver, and full reconciliation each run via the **Provenance Registry**.

## Context

ADR 0002 moved recommendations from household BoxSets to private per-user playlists, citing two Jellyfin 12.4 facts: that BoxSets could carry per-user visibility via shares (with known server-side failures, jellyfin#18534) and that playlists are user-scoped items plugins can create. Both facts turned out to be wrong or misleading, and the playlist artifact developed two structural defects:

- **The misattribution.** jellyfin#18534 concerns **playlist** shares, not BoxSet shares. ADR 0002 cited it against BoxSet shares; the issue never described BoxSet sharing at all.
- **The negative result.** A spike established that **no Jellyfin 12.x release provides any share mechanism for BoxSets**: `IHasShares`, `Shares`, and `OwnerUserId` are absent from the BoxSet surface in v12.2, v12.4, and master; `IsVisible` checks only parental controls, library-folder access, and per-child ratings. Hand-written `<Shares>` NFO is inert, and the Cutlery fork's shares code is fork-only. Per-user private recommendation **BoxSets are therefore impossible** on 12.x.
- **The episode wall.** Jellyfin's playlist item resolution recursively expands any Series into all of its episodes before filtering, so a Seed that is a TV series turns "up to 8 recommendations" into a 99+ tile wall of episodes. This is unfixable within playlists and is what motivates the BoxSet artifact.

## Decision

The recommendation artifact switches from per-user Recommendation Playlists to **household-visible Recommendation Collection BoxSets**:

1. **Artifact**: one Recommendation Collection per **Genre Group** per user (ADR 0003) — a BoxSet created through the existing collection-creation path, with members added as linked children. A series therefore renders as one whole-work tile and the 8-item member cap is real: 8 entries means 8 works.
2. **Name**: `{User} — Because You Watched {SeedTitle}` with an **em dash**. The username is the Jellyfin display name at planning time. The prefix restores attribution that playlist privacy used to provide; this overturns ADR 0002's no-username-prefix rule. Renames self-heal: the next run recomputes the name and the registered BoxSet is renamed in place — its id is stable and the registry entry never churns. Deletion applies to artifacts that fall out of the plan, not to renames. Two users with identical display names produce identically-named lists; the **Provenance Registry** (keyed by BoxSet id) disambiguates ownership regardless.
3. **Member cap**: a fixed `RecommendationMemberCap = 8`. The shared "Max items per category" setting governs **Managed Collections** only and no longer feeds recommendations.
4. **Migration**: the first run after upgrade deletes the Recommendation Playlists registered in the **Provenance Registry** — ownership proof — and the Recommendation Collections are created by the normal plan → reconcile path. Hand-made playlists are never touched. No registry schema change: collection entries keyed by BoxSet id already exist, carrying `Kind.Seed`, the owning user's id, and the Seed's name.
5. **Poster chain, revived**: each Recommendation Collection carries a poster resolved through the Seed's own Primary image, then TMDB (gated on a new optional `TmdbApiKey` setting), then Fanart.tv, then the default tile. This reverses ADR 0002's negative consequence that the poster chain was removed along with the household collections.

Household visibility is a deliberate consequence, not an oversight: up to `SeedCount` lists per user × N users are visible to everyone. Per-user private recommendation BoxSets are impossible on 12.x (see Context), so revisiting privacy waits on an upstream share mechanism.

### Considered Options

- **Per-user private BoxSets via shares**: rejected as impossible — the negative result above. No 12.x version has any BoxSet share mechanism to build on.
- **Keep playlists and fix the episode wall inside them**: rejected. The expansion happens in Jellyfin's playlist item resolution before the plugin can filter; it is not fixable from the plugin side.
- **Keep playlists but prefix usernames**: rejected. The episode wall remains, the member cap remains nominal, and the prefix would be decoration on an artifact whose privacy made the prefix pointless in the first place.
- **Household collections with no username prefix** (the pre-ADR-0002 shape): rejected. With several users' lists side by side and no prefix, attribution is lost — a household member cannot tell whose recommendations a list belongs to.

## Consequences

### Positive

- Whole works instead of episode walls; the 8-item cap is real because BoxSet members are linked children, not playlist entries.
- The TMDB/Fanart poster chain applies again, so collections look like curated artifacts rather than default tiles.
- Household members can browse recommendations from the home screen, which private playlists never allowed.
- The playlist-era bug surface (recursive expansion) is left entirely behind.

### Negative / accepted costs

- Privacy is gone by construction: every user's recommendation lists are visible to the whole household. Accepted; the alternative does not exist on 12.x.
- Identically-named lists for same-named users remain ambiguous to the eye; only the registry can tell them apart.
- The migration deletes plugin-created playlists on the first run after upgrade; a user who had curated one of those playlists by hand loses that curation.

### Behavior changes recorded here

- The recommendation artifact is a BoxSet named `{User} — Because You Watched {SeedTitle}` (em dash), household-visible; the "Because You Watched" playlists from ADR 0002's era are deleted on the first run of the new version, one per registered entry, each deletion logged.
- The recommendation member cap is a fixed 8; "Max items per category" (default 50) governs Managed Collections only. Settings wording is updated to say so; setting names, defaults, and keys are otherwise unchanged except the new optional `TmdbApiKey`.
- jellyfin#18534 must not be cited again as evidence about BoxSet shares — it is about playlist shares.
