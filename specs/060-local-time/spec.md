# Feature Specification: Local time on every screen

**Feature Branch**: `060-local-time`
**Created**: 2026-12-15
**Status**: Approved, exchange #239, 2026-12-21
**Input**: The person, in Parley exchanges #238 and #239 (conversation `always-show-messages-in-local-time`): "Messages that
are in UTC are hard to read (I don't convert it readily in my head). Can you make sure that all date/times are UTC in the
system, but displayed in the local date/time format and offset in the UI?" Their answers to the questions on exchange #238:
local means the device they are using to look at Parley, whatever its settings are; no offset is shown, just local time;
agents are always given times in UTC; an exported transcript asks which time zone to use, local by default.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The web console shows my own time (Priority: P1)

The person opens the web console on their tablet. Every time on every page - when a message was sent, a day's heading, when a
file was placed, when an agent last worked, "read at", "as of" - is in the tablet's time zone and written the way the tablet
writes dates and times. If the tablet uses a 12-hour clock, so does Parley. The computer running Parley may be in another zone
and use another format; that no longer matters.

**Why this priority**: it is the request. The person reads the console most and should never convert a time in their head.

**Independent Test**: run the console on a machine set to one zone, open it in a browser set to another zone and another
locale, and check every time on each page against the browser's clock and format.

**Acceptance Scenarios**:

1. **Given** the broker machine is in UTC-5 and the browser is in UTC+1 with a 24-hour, day-first locale, **When** the person
   opens a conversation with a message sent at 16:54 UTC, **Then** the message says 17:54 in that locale's form, and its day
   heading is the browser's day.
2. **Given** the browser uses a 12-hour clock, **When** any page shows a time, **Then** it uses the 12-hour form (for example
   5:54 PM).
3. **Given** a message sent at 23:30 UTC and a browser in UTC+1, **When** the conversation is shown, **Then** the message sits
   under the next day's heading, because the day is the person's day.
4. **Given** a page that refreshes itself, **When** new messages arrive, **Then** their times are local as well, and no time
   is ever shown first in another zone and then changed.
5. **Given** the Health page's "Most recent" column, **When** it is shown, **Then** it is local, not UTC.

---

### User Story 2 - An exported transcript asks which time to use (Priority: P2)

The person exports a conversation as text. Parley asks which time zone to write the times in: their local time (chosen
already) or UTC. The file says which one it used.

**Why this priority**: a transcript is read later and sometimes by others; the person decides what suits it. Today it is
always UTC.

**Independent Test**: export the same conversation twice, once with each choice, and compare the times and the line naming
the zone.

**Acceptance Scenarios**:

1. **Given** the person chooses Export as text, **When** the choice appears, **Then** local time is selected and UTC is the
   other option.
2. **Given** they keep local time, **When** the file is written, **Then** every time in it is in their device's zone, and the
   file's heading names that zone and its offset, so a reader elsewhere can tell.
3. **Given** they choose UTC, **When** the file is written, **Then** its times are UTC, in the device's own date and time format,
   and the heading says so.
4. **Given** the export for programs (JSON), **When** it is downloaded, **Then** nothing changes: it stays UTC and asks
   nothing.

---

### User Story 3 - The terminal and the command line show the machine's time (Priority: P3)

The person uses `parley` in a terminal. Every time it prints or draws is in that machine's zone and written in that machine's
date and time format.

**Why this priority**: they already show the machine's zone; only the format is fixed today, so the change is smaller.

**Independent Test**: run the terminal and the commands that print times under two different machine cultures and compare.

**Acceptance Scenarios**:

1. **Given** the machine's culture writes dates day first, **When** the terminal shows a time, **Then** it is written day
   first, in that culture's form.
2. **Given** a column that lines times up, **When** times differ in length in that culture, **Then** the columns still line
   up.

### Edge Cases

- The browser cannot say its zone (scripts off, or an old browser): times fall back to the broker machine's zone, as today,
  and the page says once which zone that is, by its name, code and offset, never by the machine's name.
- The device's clock or zone changes while a page is open (travel, daylight saving): the next draw uses the new zone.
- Daylight saving: a time in summer shows the summer offset and one in winter the winter offset, each by its own date.
- A time with no date shown ("14:12") belongs to today in the person's zone; one from another day also shows the day.
- Relative times ("5 minutes", "3 hours") stay relative; they do not depend on a zone.
- Agents: nothing they are given changes. Their tools, envelopes and fields stay UTC.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Times stay stored and carried in UTC. Nothing stored changes, and no migration is needed.
- **FR-002**: Every time the web console shows a person MUST be in the time zone of the browser they are using, written in
  that browser's date and time format (its locale, including a 12- or 24-hour clock).
- **FR-003**: Day headings and anything grouped by day MUST use the person's day, not the broker machine's.
- **FR-004**: No time carries an offset or zone label on screen. The per-page notes saying "Times are local (zone name)" go,
  except the fallback note of the edge case above.
- **FR-005**: The first draw of a page MUST already show local times; a time must not be seen in one zone and then switch.
- **FR-006**: The terminal and every `parley` command that prints a time MUST use the machine's zone and its date and time
  format, keeping columns aligned. They carry no note about the zone.
- **FR-007**: Exporting a conversation as text MUST ask which zone to write: the person's local time (default) or UTC. The
  file MUST name the zone it used, with its code and offset, and write every date and time in the device's own format.
- **FR-008**: The JSON export, everything given to agents, logs, and the wire MUST stay UTC.
- **FR-009**: Relative times stay as they are.

### Key Entities

- **The person's zone and format**: the browser's time zone and locale, for the web console; the machine's, for the terminal
  and the command line. Not stored by Parley beyond what the console needs to draw a page.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: On every web page, a person reading in a zone different from the broker machine's sees no time they need to
  convert: every shown time matches their device's clock.
- **SC-002**: No screen shows a raw UTC time (a trailing Z, "UTC", or an ISO form), except a text export where the person chose
  UTC.
- **SC-003**: A person can export a transcript in either zone in one extra choice, and a reader of the file can tell which.
- **SC-004**: Nothing an agent receives changes: their tools' outputs are identical before and after.

## Assumptions

- Only a person's screens change; agents' times stay UTC by the person's decision.
- The person's device settings are trusted as they are; Parley offers no zone or format setting of its own.
- The terminal has no transcript export of its own; the text export is the web console's.
- The fallback for a browser that cannot say its zone is the broker machine's zone, which is today's behaviour.
- UI changes start with high-fidelity mockups the person approves.
