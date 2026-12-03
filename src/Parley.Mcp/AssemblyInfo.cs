using System.Runtime.CompilerServices;

// Opened for the adapter's links and named as such rather than as a general invitation, on the terms the other projects
// grant.
//
// What needed it: a look just after a changed project's attach could leak a link for good (review, round 12, PR #122), a
// window of a few instructions. The test drives the registry's looks one at a time, holds an attach open at that point, and
// asks the links whether every link they made is still owned by a project, closing, or closed.
[assembly: InternalsVisibleTo("Parley.Mcp.Tests")]
