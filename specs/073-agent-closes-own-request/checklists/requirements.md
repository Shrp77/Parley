# Specification Quality Checklist: an agent closes its own request once the person has replied

**Purpose**: Validate specification completeness and quality before proceeding to planning
**Created**: 2026-12-23
**Feature**: [spec.md](../spec.md)

## Content Quality

- [x] Focused on user value and business needs
- [x] Written plainly for the person
- [x] All mandatory sections completed
- [ ] No implementation details: the tool's flag (`accept_reply`) and the outcome word are named in the spec, because they
  are what agents and the person see

## Requirement Completeness

- [ ] No [NEEDS CLARIFICATION] markers remain: two remain (the word, and to-dos), each with a default
- [x] Requirements are testable and unambiguous
- [x] Success criteria are measurable
- [x] All acceptance scenarios are defined
- [x] Edge cases are identified (a race with the person's close, to-dos, a role group, the facilitator, moves, polls,
  retention, two sessions, an empty note)
- [x] Scope is clearly bounded (agent-to-agent Requests are out, with the reason)
- [x] Dependencies and assumptions identified (feature 071's chips; feature 027's migration number)

## Feature Readiness

- [x] All functional requirements have clear acceptance criteria
- [x] User scenarios cover primary flows
- [x] The SPEC.md change is drafted before any code (spec-change.md)
