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
- FR-002: The broker is asked, not the page, so work that opened before it answered keeps its conversation listed. Work
  that opens between that answer and the conversation's own archive is filed with it, and FR-005 shows it.
- FR-003: At most 500 at a time, reading every page of the list, as before.
- FR-004: docs/operating.md says what the button files, in the whole project whatever the filter, and that a quiet
  conversation can take new work.
- FR-005 (the person chose A1): the line saying how many archived conversations are not shown also says how many hold
  work still open: "11 archived conversations are not shown, 2 with work still open.", in the web console and the
  terminal alike (one shared count, `ArchivedWork`). It reads at most ten pages of the list. The bare count means every
  archived one was seen and none holds work; otherwise it says "at least N", "not all were checked", or "could not be
  checked", never a line that reads as none. It never says more hold work than are hidden.

## Accepted cost

A quiet conversation can take new work after it is archived, and a message does not bring it back to the list. Work that
involves the person reaches their Inbox and the bell. Work between two agents reaches neither, so FR-005 counts it on the
list, beside *Show them*.
