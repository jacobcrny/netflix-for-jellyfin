# Netflix Categories

A Jellyfin plugin that turns rule-based **Categories** into synchronized, Netflix-style **Managed Collections** in a Jellyfin library, and grounds household-visible **Recommendation Collections** in each user's **User-Watched** history.

## Language

**Category**:
A named rule — item type, genre/tag filters, age and rating limits, sort order — that defines which library items belong in a **Managed Collection**.
_Avoid_: row, genre row, preset

**Match**:
A library item that satisfies every rule of a **Category** at build time.
_Avoid_: qualifying item, hit

**Managed Collection**:
A Jellyfin collection (BoxSet) owned by the plugin: it creates, synchronizes, and images it, and treats its membership as derived from a **Category**, not hand-curated. Ownership is recorded in the **Provenance Registry**; a collection that is not registered is hand-made and is never adopted, renamed, or touched.
_Avoid_: playlist, user collection

**Provenance Registry**:
A JSON state file mapping each plugin-owned artifact to the source it derives from — by id for **Managed Collections** and **Recommendation Collections**, recording each one's owning user and **Seed** — the plugin's only ownership mechanism. A missing, corrupt, or future-versioned file loads as empty, opening the first-run migration window; the migration rules are idempotent, so a lost registry re-migrates safely.
_Avoid_: manifest, index, ownership table

**Sync**:
Aligning a **Managed Collection**'s membership with its **Category**'s current **Matches**: adding newly matching items and, when configured, removing **Stale Items**.
_Avoid_: update, refresh

**Stale Item**:
An item inside a **Managed Collection** that is no longer a **Match** for its **Category**. Distinct from an **Orphaned Collection**, a whole collection whose **Category** was removed from configuration.
_Avoid_: orphaned item

**Orphaned Collection**:
A **Managed Collection** whose **Category** no longer exists in the plugin's configuration; a candidate for cleanup.
_Avoid_: stale collection, leftover collection

**Watched** (item):
An item that at least one Jellyfin user has played. Under any-user semantics, one play by anyone in the household makes the item Watched for everyone.
_Avoid_: seen, completed

**User-Watched** (item):
An item that one specific Jellyfin user has played, under the same counts-as-played rule as **Watched**: partial or resumable playback counts. Distinct from **Watched**, which aggregates the whole household; an item User-Watched by one user is not thereby User-Watched by another.
_Avoid_: personal watched, seen (per user)

**Seed**:
An item that one specific user has recently **User-Watched**, within a configurable lookback window, carrying at least one genre, that grounds that user's **Recommendation Collection**. Seeds are ranked by how many **Qualifying Results** they ground for that user — most first — but at most one Seed per **Genre Group** is chosen. A User-Watched item with no Qualifying Results, and an item with no genre, are never a Seed.
_Avoid_: source title, trigger item

**Genre Group**:
For one user, the set of that user's **Seeds** sharing one genre — the first genre of each Seed's genre list, matched case-insensitively. A Genre Group is represented by its best-ranked Seed and yields exactly one **Recommendation Collection**.
_Avoid_: genre row, genre feed

**Recommendation Collection**:
A household-visible Jellyfin collection (BoxSet) owned by the plugin, named "{User} — Because You Watched {SeedTitle}" after the best-ranked **Seed** of one of that user's **Genre Groups**, whose members are the **Qualifying Results** that Seed grounds for that user, ranked by similarity, at most 8 of them. When the user has no display name, the name is "Because You Watched {SeedTitle}" without the "{User} — " prefix. One Genre Group yields exactly one Recommendation Collection; a Seed with no Qualifying Results gets none. The username prefix restores attribution that per-user privacy no longer provides.
_Avoid_: playlist, row, "for you" row, user collection

**Qualifying Result**:
An item the user has not **User-Watched** that is similar enough to a **Seed** and highly rated enough to belong in that Seed's **Recommendation Collection**. When nothing in the user's unwatched pool is highly rated, the rating requirement is waived for that user's run and similarity alone decides.
_Avoid_: match, recommendation

**Nameless Item**:
A library item with no usable name: null, whitespace-only, or a name that empties after its trailing provider-ID suffixes are stripped. A **Nameless Item** cannot be a **Match**, a **Seed**, or a **Qualifying Result** — it is invisible to every curated artifact the plugin produces.
_Avoid_: broken item, unnamed item, empty item

**Disabled Category**:
A **Category** switched off in configuration. Its **Managed Collection** stays frozen — neither synced nor cleaned up — until the category is re-enabled or removed; a Disabled Category without a **Managed Collection** is not given one until it is re-enabled.
_Avoid_: archived, paused category
