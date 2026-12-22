# Group recommendation Seeds into Genre Groups

Date: 2026-12-22

## Status

Accepted. Decided with the maintainer in the per-Genre Recommendation Collections design review behind issue #45, whose sign-off record covers all of its implementation decisions.

## Context

A single-genre viewer gets useless recommendations under the artifact shape ADR 0002 settled: one Recommendation Playlist per Seed, so a user who has watched several shows in the same genre receives multiple near-identical "Because You Watched …" lists that differ only in the Seed's name. The genre-grouping rule must also keep `SeedCount` meaningful as a cap on *variety* rather than on raw Seeds, and it must not be entangled with whatever container carries the recommendation artifact — the grouping decision is sound whether the artifact is a BoxSet or a playlist.

## Decision

Seed selection groups by **Genre Group** and takes exactly one representative per group:

1. **A Seed must carry at least one genre.** An item with no genres is never a Seed and grounds no recommendation artifact. Existing artifacts whose Seeds lose genre status are deleted by reconciliation on the next run.
2. **A Seed's Genre Group is the first genre of its genre list**, compared **case-insensitively**. Exactly one Genre Group per Seed: the first genre, not every genre the item carries.
3. **Seed selection walks the existing ranked Seed list** — ranked by the count of **Qualifying Results** the Seed grounds, descending, with the existing recency → name → id tie-breaks — **and takes the first Seed of each new genre**, stopping at `SeedCount` distinct genres (setting default 5). The ranking algorithm is unchanged; `SeedCount` becomes a cap on distinct genres rather than a cap on Seeds.
4. **One representative Seed per Genre Group produces one recommendation artifact.** Each artifact is a pure function of its Seed; overlap between artifacts is allowed. Ranked Seeds that lose genre dedup are simply not planned — the **Provenance Registry** schema does not change to track them.
5. **The grouping decision is container-agnostic.** It does not depend on whether the artifact is a BoxSet or a playlist, and it stands independently of ADR 0004's artifact choice.

### Considered Options

- **Group by all of a Seed's genres** (an item joins every genre it carries): rejected. One Seed would then appear in multiple groups, "exactly one representative per group" loses its meaning, and a heavily-tagged item would dominate selection.
- **Compare genres case-sensitively**: rejected. "Action" and "action" would spawn two groups for the same taste, which is precisely the clone-list problem this decision exists to remove.
- **Keep `SeedCount` as a raw Seed cap** (dedup only collapses exact duplicates): rejected. A comedy binge would still consume every slot, so the viewer would see no genre variety.
- **Bake the grouping into the artifact container's rules** (e.g., Jellyfin-side collections): rejected. Grouping is planner policy over the ranked Seed list; tying it to a container would make it untestable at the planner seam and un-reusable if the container changes again.

## Consequences

### Positive

- One Recommendation artifact per genre per user instead of a wall of clones; the viewer sees variety up to `SeedCount` genres.
- The rule is a pure function of the ranked Seed list, so it lives at the existing planner seam and is unit-testable without any Jellyfin surface.
- Being container-agnostic, the rule survives the next artifact-shape change untouched.

### Negative / accepted costs

- A Seed whose first genre is a poor match for the rest of its genres still lands in that group; only the first genre decides.
- Ranked Seeds that lose genre dedup are invisible in plan output — their absence is the signal, consistent with ADR 0001's treatment of suppression.
- Genre-less items never ground recommendations at all: an install that tags nothing gets no recommendation artifacts, which is the deliberate answer to "untagged one-offs shouldn't spawn generic lists".

### Behavior changes recorded here

- `SeedCount` (default 5) now caps distinct genres in a user's plan rather than the number of Seeds.
- A User-Watched item with no genres is no longer a Seed; artifacts from earlier runs whose Seeds lost genre status are deleted by the next reconciliation.
