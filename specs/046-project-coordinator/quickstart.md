# Quickstart: Project coordinator (scope 1)

1. Start a test broker and console (never the live ones): `tools/Parley.Screens` scenario, or the web tests' loopback.
2. Agents page: open `billing`, choose **Make coordinator**. The row shows the coordinator mark.
3. Roadmaps: open a roadmap, **Ask the agents how it stands**. The page says the answers go to `billing` to merge and
   shows the words. Send.
4. Answer each check Request with a Result (as each agent). After the last, `billing` holds one Request in the check's
   conversation, quoting every answer, recorded as the person's.
5. As `billing`, call `propose_roadmap` with `revises` set. Confirm it on the proposals page.
6. Retire `billing`: the project has no coordinator. Run another check: when all answer, the Merge page says it is
   ready to merge by hand, and why.
7. Terminal: the same, from a roadmap's view and an agent's row.
