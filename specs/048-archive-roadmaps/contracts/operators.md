# Contract: operator operations (SPEC.md §10.2)

| Operation | Behaviour |
|---|---|
| `roadmaps(archived?)` | Without `archived`, the roadmaps not archived, as today. With it, only the archived ones, each with when it was archived. |
| `roadmap(id)` | Unchanged, plus `archived_utc` when archived. |
| `archive_roadmap(id, revision)` | Archive a roadmap. Refused when there is none, it is archived already, or `revision` is not current. Changes nothing else. |
| `restore_roadmap(id)` | Restore an archived roadmap. Refused when there is none or it is not archived. |
| `delete_roadmap(id, revision, confirm_title)` | Delete an archived roadmap for good. Refused when there is none, it is not archived, `revision` is not current, or `confirm_title` is not its title. Removes the roadmap, its items and its record of checks; keeps every conversation. Its number is never used again. |

Each change returns `RoadmapChangeReply { done, problem }`.

Wire (`proto/parley.proto`, `Operators`):

```proto
rpc Roadmaps(RoadmapsRequest) returns (RoadmapsReply);       // was Empty
rpc ArchiveRoadmap(RoadmapRevisionRequest) returns (RoadmapChangeReply);
rpc RestoreRoadmap(RoadmapRequest) returns (RoadmapChangeReply);
rpc DeleteRoadmap(DeleteRoadmapRequest) returns (RoadmapChangeReply);

message RoadmapsRequest { bool archived = 1; }
message RoadmapRevisionRequest { int64 id = 1; int32 revision = 2; }
message DeleteRoadmapRequest { int64 id = 1; int32 revision = 2; string confirm_title = 3; }
// RoadmapSummary.archived_utc = 7; RoadmapDetail gains archived_utc.
```

Refused for an archived roadmap, with "Restore it first": `EditRoadmap`, `ConfirmProposal` with it as target,
`BeginRoadmapCheck`.
