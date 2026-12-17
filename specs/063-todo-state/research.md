# Research: 063 to-do state

## How a folded message is recognised
- **Decision**: from the broker's record (to-do group, outcome, `parley:broker` responder, person seat as sender) plus the
  person's own Result words compared with Mark done's fixed words.
- **Rationale**: payloads are inert (SPEC.md §13); the group and responder can only be written by the broker.
- **Alternatives**: a new payload marker on Mark done (wire change for a display concern; rejected); folding every person
  Result on a to-do (would hide words the person typed; rejected, FR-003).

## Telling Close from a conversation close
- **Decision**: the broker's fixed sentence for `close_request`, made a Core constant shared by writer and reader.
- **Alternatives**: a `closed_by: "request"` payload field (changes what agents receive; rejected for a display need);
  comparing with the conversation's close time (not in the export).

## Close on the last to-do and the close vote
- **Decision**: counts as the person's yes, as Mark done does (owner, exchange #251: "same behavior, just different
  outcome"; the owner was told the recommendation and said proceed).
- **Alternatives**: only Mark done votes (the person would have to close the conversation by hand after closing their last
  to-do, which is the case §5.0's rule was added to remove).

## Terminal key
- **Decision**: Alt+t. c, w, o, n and d are taken in the transcript (mockup, approved).
