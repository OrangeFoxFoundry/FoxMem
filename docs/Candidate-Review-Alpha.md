# Candidate review alpha

This additive update is based on the uploaded FoxMem source and the
FoxMem-Chat-Alpha changes. It adds a page at /candidates; the existing
Candidates navigation previously linked to /#pending-candidates.

## Install

Stop your launcher, review or commit existing work, then overlay the
archive's files onto your solution root. Run:

    dotnet build Engram.slnx --no-incremental
    dotnet test Engram.slnx

Restart your launcher using -EnableLearning for automatic candidate extraction.
Open http://127.0.0.1:5001/candidates.

## Behaviour

- Pending, approved, rejected and all views (latest 100 for each filter).
- Search the loaded candidates by text, subject, evidence or tags.
- Inspect evidence, subject, memory type, importance and review date.
- Approve or reject with explicit confirmation.
- Optional memory comparison: retrieve persisted recommendations or run a fresh
  check. Comparison alone does not create or modify memories.
- Conflicting approvals use the existing API's HTTP 409 safeguard. The UI does
  not merge, replace, edit, or automatically approve memories.
- The existing overview links to the dedicated page.
- No change to schema, storage, API endpoints, launcher, or package references.
- Approving a candidate uses the existing candidate ID as the saved memory ID.
  The existing background worker will index the saved memory when embeddings
  are enabled. Rejected candidates remain in review history.
- Model comparisons are advisory and incomplete when the comparison limit is
  reached. Reports loaded from storage refer to current memory content, not a
  frozen historical text snapshot.
- Added two integration tests for approval/rejection list transitions and
  conflicting approval without overwrite.

## Verification

.NET is not installed in the preparation environment, so the C# build, xUnit
tests and live UI have not been executed here. Run the above commands locally.
