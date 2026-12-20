# Suppress empty Seed collections in the planner

Date: 2026-12-21

## Status

Accepted.

Extends issue #16 Option B (decided 2026-12-20 by the maintainer): the decision is kept in full, and its locus moves from the adapter to the lifecycle planner, superseding the adapter-only implementation in commit `a160070`.

## Context

Jellyfin hides empty BoxSets from every hierarchy view: a **Recommendation Collection** created with zero members exists and is registered, but is invisible to users. Issue #10's checkpoint-B findings flagged these empty collections, and issue #16 asked whether to suppress creating them.

Issue #16 weighed three options:

- **A — keep the current behavior**: create one registered collection per **Seed** even with zero members. It is invisible while empty and populates as soon as a matching unwatched candidate appears. Costs: a registry entry for a BoxSet Jellyfin hides from every view, and — since #23 — the TMDB/Fanart poster chain running every build for a collection nobody can see.
- **B — suppress at creation**: skip creation and registration when a Seed's plan has zero matching unwatched candidates.
- **C — a "planned but suppressed" lifecycle state**: a sixth outcome and registry state.

The maintainer chose **B** on 2026-12-20, implemented adapter-only in commit `a160070`: a guard in `ApplyCreateAsync` (`Kind == Seed && memberIds.Count == 0` → log, return the registry unchanged). B beat A by eliminating A's two costs, and beat C by adding no new registry state and no interaction with the #11 orphan-cleanup toggle to settle: absence from the registry **is** the suppressed state, and re-entry is the existing Create path — the planner keeps emitting the plan every run, so the collection is created fresh the moment a matching candidate appears.

The adapter-only locus was a deliberate compromise at the time: the engine seams stayed untouched. Issue #26 then moved lifecycle policy into the engine planners — the plans now carry the whole lifecycle truth — which made the adapter's guard an outlier: the adapter was re-deriving a decision the planner is better placed to make.

## Decision

Empty-Seed suppression is the **lifecycle planner's** decision (`ManagedCollectionPlanner`): a Seed plan with zero members yields no Create plan unless its collection is already registered. The decision itself is unchanged from issue #16 Option B:

- **Absence from the registry is the suppressed state.** No sixth outcome enum member; the five-outcome lifecycle and its exhaustive switch are untouched.
- **Re-entry is the ordinary Create path.** The planner re-emits the Create plan on a later run as soon as a matching candidate appears, and the collection is created fresh then.
- **Non-goals preserved from #16:**
  - A registered Recommendation Collection that later empties out keeps its Keep behavior — it stays registered and refills when candidates appear. Suppression is a creation-time decision only.
  - Category sources are unaffected — an empty Category collection is a visible, deliberate statement that the rule matches nothing today.

The adapter's guard (commit `a160070`) is removed: every Create plan reaching `ApplyCreateAsync` now carries the membership to materialize.

## Consequences

### Positive

- One locus for lifecycle policy: the planners decide, the adapter executes. The adapter no longer re-derives suppression, sync-versus-freeze, or category matching.
- Suppression is unit-testable at the planner seam; the adapter has no test surface by design.
- Option B's targeted costs stay eliminated: no registry entries for invisible empty BoxSets, and no poster chain run for them.

### Negative / accepted costs

- Planner-level suppression is invisible in the plan output: there is no "suppressed" plan to inspect — the absence of a Create plan is the signal, exactly as absence from the registry is the suppressed state.

### Behavior changes recorded here

- An **emptied Categories list** is no longer resurrected with the default catalog: issue #26 removes the adapter's `Categories.Length == 0 → GetDefaults()` fallback. An emptied configuration plans no Category collections; registered ones become **Orphaned Collections**, and cleanup executes per the EnableOrphanCleanup toggle. A user who empties the list expects their collections gone (or untouched when cleanup is off), not replaced by the defaults.
- Existing empty Recommendation Collections from runs before suppression stay registered (invisible, harmless); only new creations are suppressed. They can be deleted by hand or left alone. (Carried over from #16's implementation note.)
