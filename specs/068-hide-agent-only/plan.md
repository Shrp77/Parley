# Plan: Leave agent-to-agent conversations out of the list

Spec: [spec.md](spec.md). Drawings: `artifacts/mockups/067-agent-only/boards` (git-ignored), approved in exchange #312.
Version 0.74.0, protocol 0.30. No schema change.

## Decisions

1. **The wire asks to omit, not to include.** `ListConversationsRequest.omit_agent_only = 7`. False lists them, so the Inbox,
   the pickers and `parley open` cannot lose a conversation by not knowing the field (FR-004).
2. **The broker counts everything left out, once, exactly.** The reply gains `agent_only_omitted = 4` and `open_omitted = 5`.
   This replaces `ArchivedWork`, which read up to ten pages from the client and could end uncertain.
3. **One rule in C#** for who is in a conversation: `ConversationSummary.AgentOnly`, from `PersonSeat.Role`. The store's SQL says
   the same thing, and a test holds the two together.
4. **One place for the words**: `ConversationsView`, for the line, the card and "Between ...".
5. **The terminal asks the broker for the agent picked**, rather than filtering one page itself, so its counts are that agent's.
6. **How the list is being looked at is one type**, `ConversationsPlace`. The page's links, its forms, its redirects and the
   *End selected* and *Destroy* pages all carry it, so none can drop a switch.
7. **A resize never undoes a newer read** in the terminal: the swap of the rows drops a redraw of what is no longer shown.

## Constitution and constraints

Reading only: no agent operation changes, nothing is told to an agent, and no authority moves. Agents' names are drawn as
somebody else's text, neutralised as elsewhere.
