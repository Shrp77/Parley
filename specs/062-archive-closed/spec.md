# Feature 062: Archive all closed files what the person sees as closed

Asked by the person in Parley exchanges #241 and #242 (conversation archive-all-closed-not-archiving), who chose option A.

## Problem

The conversation list tags a conversation *still open* when some work in it is waiting, and shows nothing else about its
state. *Archive all closed* filed only conversations that had ended (every participant agreed, or the person ended it). A
conversation that had only gone quiet carried no tag, so it looked closed, and the button filed none of them: "0
conversations archived".

## Story

The person presses *Archive all closed*. Every conversation in the list without a *still open* tag, ended or quiet, is
archived. One with work still open is never archived, nor one already archived. Ticks are ignored.

## Requirements

- FR-001: *Archive all closed* archives every conversation the broker lists that holds no open exchange and is not
  archived, whether or not it has ended.
- FR-002: The broker is asked, not the page, so work that opened since the page was drawn keeps its conversation listed.
- FR-003: At most 500 at a time, reading every page of the list, as before.
- FR-004: docs/operating.md says what the button files and that a quiet conversation can take new work, which still
  reaches the Inbox.

## Accepted cost

A quiet conversation can take new work after it is archived, and a message does not bring it back to the list. The work
still reaches the person's Inbox and the bell, and the list keeps the count of archived conversations with *Show them*.
