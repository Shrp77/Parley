# Tasks: 063 to-do state on the to-do entry, and Close

## Phase 1: Spec and shared rule
- [ ] T001 SPEC.md §5.0, §5.3, §10.2 close_request row, §17 Q18; protocol 0.26 -> 0.27
- [ ] T002 [P] `src/Parley.Core/ClosedWords.cs`: the broker's close sentences as constants; ConversationRepository uses them
- [ ] T003 `src/Parley.Client/Rendering/TodoEndings.cs`: Of, Folds, Line
- [ ] T004 Unit tests for TodoEndings (each kind, fold rules, worded Result kept, pruned, non-to-do)

## Phase 2: Broker (US2, FR-009)
- [ ] T005 Move AgreeOnTheLastTodo into ConversationRepository; Broker's Result path calls it
- [ ] T006 CloseRequestAsync on a to-do runs it in the same write
- [ ] T007 Store/broker tests: last to-do Close votes yes and concludes; another open item, no vote; non-to-do, no vote

## Phase 3: Web (US1, US2)
- [ ] T008 DetailModel: EndingOf, Folded, IsTodo, ThreadSize without folded, OnPostCloseTodoAsync
- [ ] T009 _Conversation: skip folded turns, pill, Close beside Mark done on to-dos, no ghost on to-dos
- [ ] T010 Detail.cshtml: close-todo form and click handler
- [ ] T011 Inbox: Close beside Mark done on to-do rows
- [ ] T012 components.css: .todo-state pill and Close button
- [ ] T013 Web tests: fold, pill, Close only on to-dos, Close handler refuses a non-to-do

## Phase 4: Terminal (US1, US2)
- [ ] T014 Reading.Lines(export): skip folded, ending line under the to-do line
- [ ] T015 ClosingATodo with Alt+t in the transcript and the Inbox window
- [ ] T016 Terminal tests: transcript fold, Alt+t declared and live only with a to-do waiting

## Phase 5: Finish
- [ ] T017 surfaces/broker.md, CLAUDE.md State, VersionPrefix 0.71.0
- [ ] T018 Unit + smoke runs; screenshots of the built result against the mockups
- [ ] T019 3x Green review gate; PR; ask the owner to merge
