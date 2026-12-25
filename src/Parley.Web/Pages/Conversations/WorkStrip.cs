using Parley.Client.Views;

namespace Parley.Web.Pages.Conversations;

/// <summary>What <c>_WorkStrip</c> draws at the foot of an open Request (feature 076).</summary>
/// <param name="Page">The conversation.</param>
/// <param name="Work">The agents said there, one row each.</param>
public sealed record WorkStrip(DetailModel Page, IReadOnlyList<WorkHere> Work);
