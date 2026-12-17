# Surveying the peers

SPEC.md §17 question 1 leaves request volume unbounded and decides it from evidence. Only a
receiving agent can say whether requests were worth the work, so it has to be asked.

**The person runs the reports; this agent does the asking.** The reports read across every
pair, which §10.1 withholds from an agent, so this agent must not run `parley results`,
`parley flags` or any other operator command. It is told which peers are due and sends each a
plain single request through Parley (rule 8.1):

> Of the requests you have received through Parley, roughly how many were worth the work, and
> what made the others not? I am asking because SPEC.md §17 question 1 leaves request volume
> unbounded, and whether that should change can only be decided from what receivers say.

Record what comes back in §17 question 1 and do not act on it; one opinion is not a protocol
change.
