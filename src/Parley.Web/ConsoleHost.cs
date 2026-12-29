using Microsoft.AspNetCore.DataProtection;
using Parley.Client;
using Parley.Configuration;



namespace Parley.Web;

/// <summary>
/// Builds the operator's console, wherever it is being started from.
/// </summary>
/// <remarks>
/// <para>
/// The console renders what SPEC.md §10.2 grants a person, and binds every operation of that
/// section. Each that changes something
/// describes what it will do before it does it, and none is reachable by following a link — a GET
/// describes and only a POST acts, so nothing that crawls a page left open can destroy anything.
/// </para>
/// <para>
/// It opens no database. §4 gives the store to one broker process, and a second reader of that
/// file is the corruption the section exists to prevent — so every fact rendered here arrives
/// over the transport, per request, from a broker.
/// </para>
/// <para>
/// Here rather than in the entry point because there are two callers: this assembly's own
/// <c>Main</c>, and <c>parley-web-ui</c>. Two callers building a host each is two hosts that
/// differ the first time one of them is edited, and the differences that matter — the loopback
/// default, the log providers, the content root — are exactly the ones nobody would notice.
/// </para>
/// </remarks>
public static class ConsoleHost
{
    /// <summary>Where the web UI listens when nothing says otherwise.</summary>
    /// <remarks>
    /// <see cref="WebUiAddress.Loopback"/>, which is where the number lives and where the reason
    /// for it is written down. Kept here as a name because this is the assembly that binds it, and
    /// a host that did not state its own default would send every reader to find out elsewhere.
    /// </remarks>
    public const string LoopbackAddress = WebUiAddress.Loopback;

    /// <summary>What the console's form tokens are tied to. Changing it refuses every form on a page already open.</summary>
    internal const string ApplicationName = "Parley.Web";

    /// <summary>Builds the console.</summary>
    /// <param name="args">The command line, as a host reads one.</param>
    /// <param name="address">Where to listen, or null for <see cref="LoopbackAddress"/>.</param>
    /// <param name="warn">Where to say that a non-loopback address was chosen.</param>
    /// <param name="fallbackBroker">
    /// The broker to offer when this machine's manifest names no projects — what every other
    /// operator command would have connected to. Null to offer none.
    /// </param>
    /// <param name="deploymentRoot">
    /// The deployment root whose settings.json may list further host names (<c>webUi.hosts</c>), or null to answer only
    /// this machine's own names. A seam: <see cref="RunAsync"/> passes the machine's root, and a test passes its own.
    /// </param>
    /// <returns>The application, built and not yet running.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public static WebApplication Build(
        string[] args,
        string? address = null,
        TextWriter? warn = null,
        string? fallbackBroker = null,
        string? deploymentRoot = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        // ContentRootPath anchored to the executable rather than to wherever it was launched
        // from. The default is the current directory, which is right for `dotnet run` in a
        // project folder and wrong for every other way this is started: an operator running it
        // from their repository, or a scheduled task with no meaningful working directory.
        //
        // The host reads its content root for more than assets, and nothing in the test suite
        // would catch it going wrong: WebApplicationFactory sets the content root from the test
        // project, so the tests always look in the right place.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });

        // Requests and errors, never message text or payloads. §9.4's retention governs the
        // store; a copy of a message in a web log is governed by nothing and would outlive the
        // prune meant to reclaim it.
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole();

        // Quiet by default, like the broker: per-request routing narration would bury a log that
        // is meant to be read.
        //
        // Nothing diagnostic is lost. A page that throws logs at Error, a bind that fails logs at
        // Error, and the commands that start this each print the address themselves.
        //
        // Raisable rather than final: the host binds `Logging` from configuration, so
        // `Logging__LogLevel__Default=Information` in the environment restores every line.
        // This is a floor and not a ceiling, because the one time somebody wants that narration is
        // the time they cannot rebuild to get it.
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        var chosen = address
            ?? builder.Configuration["urls"]
            ?? builder.Configuration["ASPNETCORE_URLS"];

        if (chosen is null)
        {
            builder.WebHost.UseUrls(LoopbackAddress);
        }
        else
        {
            builder.WebHost.UseUrls(chosen);

            if (!IsLoopback(chosen))
            {
                (warn ?? Console.Error).WriteLine(
                    "Parley console: binding an address that is not loopback. Anything able to "
                    + "reach a broker can claim to be any agent (SPEC.md §16); this console is "
                    + "not an authentication boundary.");
            }
        }

        // **Only requests that name this console's own host are served.** With no
        // allow-list the host accepts any Host header, so a page whose own name an attacker points at 127.0.0.1 — DNS
        // rebinding — is same-origin with this console in the person's browser: it reads a form, takes its antiforgery
        // token and posts it back. Antiforgery is the only thing between a
        // browser and purge and every transcript, so the Host is checked before anything else. Set only when
        // the deployment has not chosen its own `AllowedHosts`.
        // The names the person listed in settings.json (webUi.hosts), for a forwarder such as Tailscale's serve that hands
        // this loopback console a request under its own name. Read once: a change takes the console's next start.
        IReadOnlyList<string> listed = [];
        IReadOnlyList<string> leftOut = [];

        if (deploymentRoot is { Length: > 0 })
        {
            listed = ParleySettings.ReadWebUiHosts(deploymentRoot, out leftOut);
        }

        foreach (var why in leftOut)
        {
            (warn ?? Console.Error).WriteLine("Parley console: " + why);
        }

        if (listed.Count > 0 && builder.Configuration["AllowedHosts"] is null)
        {
            (warn ?? Console.Error).WriteLine(
                "Parley console: also answering to " + string.Join(", ", listed) + " (settings.json, webUi.hosts). "
                + "Anyone who can reach those names acts as you: the console has no sign-in.");
        }

        builder.Configuration["AllowedHosts"] ??= AllowedHosts(chosen, listed);

        // The application part named rather than discovered. Razor Pages are found by walking the
        // entry assembly and its dependencies, and the entry assembly is not this one when a
        // test or another tool hosts it, which would find no pages, because those are compiled
        // into this assembly. Every route would 404 and nothing would say why.
        builder.Services
            .AddRazorPages()
            .AddApplicationPart(typeof(ConsoleHost).Assembly);

        // **A form outlives the console that drew it.** Its token is tied to the application's name, which is otherwise the
        // folder the console runs from. An installed tool's folder carries its version, so every update refused each form on a
        // page already open, and a message sent from one could never go (exchange #223).
        builder.Services.AddDataProtection().SetApplicationName(ApplicationName);

        builder.Services.AddSingleton(_ => BrokerDirectory.FromManifest(
            null,
            fallbackBroker is { Length: > 0 } offer ? new FallbackBroker(offer) : null));

        // A singleton because a seat is an open connection that has to outlive the request which
        // took it, and disposed with the host because an attachment that outlives the console is
        // a person the deployment still believes is present.
        builder.Services.AddSingleton(services =>
            new Parley.Client.Seating.SeatBook(
                services.GetRequiredService<BrokerDirectory>().AgentsFor));

        // What the console has told the person, for the bell. One for the process, because one console serves one person.
        builder.Services.AddSingleton<Notifications.NotificationLog>();

        // What a tile shows of a placed text file, read once a file for the process rather than at every follow.
        builder.Services.AddSingleton<TextGlimpses>();

        builder.Services.AddSingleton<EnrolmentRuns>();

        // What the page for adding a computer has to know of this one (feature 083).
        builder.Services.AddSingleton<AddComputer.ThisComputer>();

        // What the Inbox last asked about which questions are still open. One for the process, for the same reason.
        builder.Services.AddSingleton<Parley.Client.Seating.StillOpenAsks>();

        // When the person asked for an agent to start from a conversation, so one press is one start.
        builder.Services.AddSingleton<StartsAsked>();

        // Which machines' runners cannot take turns, read for every page at most every few seconds (feature 049).
        builder.Services.AddSingleton(services => new RunnerBanners(services.GetRequiredService<BrokerDirectory>()));

        var app = builder.Build();

        // **Nothing another site starts reaches a page.** A page here does things on a GET: it takes the person's seat and
        // records their mail as delivered. An image or a link on any site the person visits would send that GET with the
        // console's own Host, which the host check admits, and forge the delivery record (review, lens 2 run 66). The
        // browser says who started a request; another site, or another port on this machine, is refused before any page
        // runs. A typed address or a bookmark says `none`, the console's own pages `same-origin`.
        //
        // A listed name must also say who asked. A browser sends Sec-Fetch-Site only to a secure origin: loopback is one, and a
        // listed name forwarded over HTTPS is one, but over plain HTTP (a port proxy, `tailscale serve --http`) nothing
        // arrives, and an image or a navigation another site started reached a page that acts (review, lens 2 run A on
        // d99806d9). So a listed name is answered only to a browser that marks its requests, which means only over HTTPS.
        app.Use(async (context, next) =>
        {
            if (StartedElsewhere(context)
                || (listed.Count > 0
                    && !context.Request.Headers.ContainsKey("Sec-Fetch-Site")
                    // The header as sent: Request.Host decodes an xn-- label to Unicode, which the ASCII list never matched
                    // (review, lens 2 run 3 on 6fde4ef3).
                    && listed.Contains(new HostString(context.Request.Headers.Host.ToString()).Host, StringComparer.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync(StartedElsewhereSaid, context.RequestAborted).ConfigureAwait(false);

                return;
            }

            await next(context).ConfigureAwait(false);
        });

        // **No other page may frame this one.** The console can purge an agent and read every transcript, and a page in
        // another tab that frames it can place its own buttons over the console's and have the person press them
        // (clickjacking). `frame-ancestors` is the current control and `X-Frame-Options` the one older browsers read.
        // The rest of the policy is only what costs nothing: the pages carry inline scripts, so a script policy would
        // need a nonce on every one of them, and none is claimed here.
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;

            // The one page the console frames itself, a roadmap item's conversation, may be framed by the console's own
            // pages and no other; every other page by nothing.
            var framed = Embedded(context);

            headers["X-Frame-Options"] = framed ? "SAMEORIGIN" : "DENY";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Content-Security-Policy"] =
                $"frame-ancestors {(framed ? "'self'" : "'none'")}; base-uri 'none'; object-src 'none'; form-action 'self'";

            await next(context).ConfigureAwait(false);
        });

        // Every time on a page is in the browser's zone and written its way, as its own cookie says (specs/060-local-time).
        app.Use(async (context, next) =>
        {
            Parley.Client.Rendering.PersonClock.Use(BrowserClock.Of(context));

            await next(context).ConfigureAwait(false);
        });

        app.MapRazorPages();
        MapBrand(app);

        return app;
    }

    /// <summary>What a request another site started is told.</summary>
    internal const string StartedElsewhereSaid =
        "This console answers only its own pages, and an address typed or bookmarked. Open it from its own address.";

    /// <summary>Whether the browser says another site started a request.</summary>
    /// <param name="context">The request.</param>
    /// <returns>
    /// True when <c>Sec-Fetch-Site</c> is <c>cross-site</c> or <c>same-site</c>, or <c>Sec-Purpose</c> says the browser is
    /// prefetching or prerendering.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A speculative load is refused whoever asked for it. Chrome sends speculation rules from another loopback port's
    /// page as <c>Sec-Fetch-Site: none</c>, the same as a typed address, so the site header alone let that page have the
    /// Inbox run and mark the person's mail delivered with the person never seeing it (review, lens 2 run S3 on
    /// 3b752970). A page the person then opens is fetched again, so nothing they asked for is lost.
    /// </para>
    /// <para>
    /// <c>same-site</c> is refused too: on a loopback address every port is the same site, so another program's page on
    /// this machine reads as one. A request with no such header comes from something that is not a browser, or one too
    /// old to send it, and is left to the host check.
    /// </para>
    /// </remarks>
    internal static bool StartedElsewhere(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Request.Headers["Sec-Purpose"]
            .Any(line => (line ?? string.Empty).Contains("prefetch", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Every value: a header written twice reads as one joined text ('none,cross-site'), which no comparison matched.
        return context.Request.Headers["Sec-Fetch-Site"]
            .SelectMany(line => (line ?? string.Empty).Split(','))
            .Select(site => site.Trim())
            .Any(site => string.Equals(site, "cross-site", StringComparison.OrdinalIgnoreCase)
                || string.Equals(site, "same-site", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether a request is the console framing one of its own conversation pages.</summary>
    /// <param name="context">The request.</param>
    /// <returns>True for the conversation page asked for with <c>embed</c> and loaded into a frame, and for what such a page follows.</returns>
    /// <remarks>
    /// <para>
    /// <b>Embedded drops the console's frame, and with it the project's name.</b> An agent's message renders as live
    /// links, so a link with <c>embed</c> opened as a page of its own would hide which project the person's act lands in.
    /// So only the conversation page embeds, the one a roadmap's item frame loads, and only when the browser says it is
    /// loading a frame (<c>Sec-Fetch-Dest</c>, which a page cannot set for a link the person follows).
    /// </para>
    /// <para>
    /// <b>What the framed page's script reads is drawn as the frame was</b>, or its links would lose <c>embed</c> at the first
    /// read. The browser says <c>empty</c> for a script's read, never for a page it opens, and only the Follow handler counts.
    /// It must be the one handler named: two joined, one of them empty, read as <c>Follow</c> while the whole page is drawn.
    /// </para>
    /// </remarks>
    internal static bool Embedded(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var kind = context.Request.Headers["Sec-Fetch-Dest"].ToString();

        return context.Request.Query.ContainsKey("embed")
            && context.Request.Path.StartsWithSegments("/Conversations/Detail", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(kind, "iframe", StringComparison.Ordinal)
                || (string.Equals(kind, "empty", StringComparison.Ordinal)
                    && context.Request.Query["handler"] is { Count: 1 } handler
                    && string.Equals(handler[0], "Follow", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The brand images, the fonts and the stylesheets, and the names they are reached by.</summary>
    /// <remarks>
    /// A fixed table rather than a name composed from the route. The alternative reads a
    /// manifest resource named by whatever a caller asked for, which is the same shape as
    /// serving a file named by a caller — and while assembly resources hold no directories to
    /// escape into, a lookup that can be pointed at anything is not worth having for the sake of
    /// three entries. The icon font is Material Symbols Outlined (Apache License 2.0), cut down to
    /// the icons the console names; see the comment beside it in the layout. The text face is Roboto Flex (SIL Open Font
    /// License 1.1), cut to Latin with only its weight and optical size left to vary, and its licence is served beside it,
    /// as the licence asks of anything that distributes the font.
    /// </remarks>
    private static readonly (string Route, string Resource, string ContentType)[] Brand =
    [
        ("icon.png", "Parley.Web.Brand.icon.png", "image/png"),
        ("wordmark.png", "Parley.Web.Brand.wordmark.png", "image/png"),
        ("material-symbols.woff2", "Parley.Web.Brand.material-symbols.woff2", "font/woff2"),
        ("roboto-flex.woff2", "Parley.Web.Brand.roboto-flex.woff2", "font/woff2"),
        ("roboto-flex-license.txt", "Parley.Web.Brand.RobotoFlex-OFL.txt", "text/plain; charset=utf-8"),
        ("tokens.css", "Parley.Web.Brand.tokens.css", "text/css; charset=utf-8"),
        ("components.css", "Parley.Web.Brand.components.css", "text/css; charset=utf-8")
    ];

    /// <summary>Serves the brand images out of the assembly.</summary>
    /// <param name="app">The application to add the routes to.</param>
    /// <remarks>
    /// <c>/favicon.ico</c> is mapped alongside because a browser asks for it whether or not the
    /// page names one, and an unmapped one is a 404 in the log of every console for ever. It is
    /// answered with the PNG, which every browser this console runs in accepts.
    /// </remarks>
    private static void MapBrand(WebApplication app)
    {
        foreach (var (route, resource, contentType) in Brand)
        {
            app.MapGet($"/brand/{route}", (HttpContext context) => Image(context, resource, contentType));
        }

        app.MapGet("/favicon.ico", (HttpContext context) => Image(context, Brand[0].Resource, Brand[0].ContentType));

        // The person's palette as a stylesheet (feature 042): a ready-made one by name, or one built from a base hue,
        // chroma and harmony. The query comes from the person's browser storage, so only a known name or whole numbers in
        // range are taken, and nothing from it but computed colours reaches the response.
        app.MapGet("/brand/palette.css", (HttpContext context) =>
        {
            var query = context.Request.Query;
            var palette = Palettes.Palette.FromQuery(
                query["name"].FirstOrDefault(), query["hue"].FirstOrDefault(), query["chroma"].FirstOrDefault(), query["harmony"].FirstOrDefault());

            if (palette is null)
            {
                return Results.BadRequest();
            }

            context.Response.Headers.CacheControl = "public, max-age=86400";

            return Results.Text(Palettes.Scheme.Stylesheet(palette), "text/css; charset=utf-8");
        });
    }

    /// <summary>Reads one embedded file, as a response.</summary>
    /// <param name="context">The request being answered.</param>
    /// <param name="resource">The manifest resource name.</param>
    /// <param name="contentType">The media type to answer with.</param>
    /// <returns>The file, or a 404 if the assembly does not carry it.</returns>
    /// <remarks>
    /// Cached for a day rather than for ever. The brand outlives any single run of the console
    /// so it is worth caching, and it is served from a name that does not change with its
    /// contents — so a cache that never expired would be one an operator could only clear by
    /// knowing to.
    /// </remarks>
    private static IResult Image(HttpContext context, string resource, string contentType)
    {
        var stream = typeof(ConsoleHost).Assembly.GetManifestResourceStream(resource);

        if (stream is null)
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "public, max-age=86400";

        return Results.Stream(stream, contentType, enableRangeProcessing: false);
    }

    /// <summary>Builds the console and runs it until it is stopped.</summary>
    /// <param name="args">The command line, as a host reads one.</param>
    /// <param name="address">Where to listen, or null for <see cref="LoopbackAddress"/>.</param>
    /// <param name="warn">Where to say that a non-loopback address was chosen.</param>
    /// <param name="fallbackBroker">
    /// The broker to offer when this machine's manifest names no projects. Null to offer none.
    /// </param>
    /// <param name="serving">
    /// Called once the console has bound and started, with the addresses it listens on. Null to be told nothing.
    /// </param>
    /// <param name="cancellationToken">Stops the console.</param>
    /// <remarks>
    /// <para>The machine's deployment root is found here, at the top, and handed to <see cref="Build"/>.</para>
    /// <para>
    /// <b>Told after the start, never before.</b> A broker that starts the console announces it to a person only once
    /// this has been called. Whether the address accepts a connection is no answer: another program can hold it while
    /// this console fails to bind.
    /// </para>
    /// </remarks>
    /// <returns>A task completing when the console stops.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public static async Task RunAsync(
        string[] args,
        string? address = null,
        TextWriter? warn = null,
        string? fallbackBroker = null,
        Func<IReadOnlyCollection<string>, Task>? serving = null,
        CancellationToken cancellationToken = default)
    {
        var app = Build(
            args, address, warn, fallbackBroker, ProjectManifest.Locate(null, Environment.GetEnvironmentVariable));

        // Started and waited on separately rather than through RunAsync, which takes no token,
        // so the caller's cancellation stops the console: one that ignored the interrupt would
        // hold its process open after everything an agent depends on had stopped.
        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // StartAsync returns once Kestrel has bound every address, so what is read here is what it bound.
            if (serving is not null)
            {
                await serving([.. app.Urls]).ConfigureAwait(false);
            }

            await app.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Stopped explicitly rather than left to the wait, which stops the host on some paths
            // out and not on others: a console nobody stopped would go on serving a deployment
            // that had shut down.
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The Host names this console answers to, separated as <c>AllowedHosts</c> reads them.</summary>
    /// <param name="chosen">The address it binds, or null for the loopback default.</param>
    /// <param name="listed">Further whole host names the person listed (settings.json, <c>webUi.hosts</c>).</param>
    /// <returns>The loopback names, each host the bind address names, and the listed names.</returns>
    /// <remarks>
    /// A bind on every interface (<c>*</c>, <c>+</c>, <c>0.0.0.0</c>, <c>[::]</c>) names no host, so this machine's own
    /// name is allowed for it — what a person on the network types — and never a wildcard, which would be the rebinding
    /// hole again. Somebody who reaches it by an IP address sets <c>AllowedHosts</c> themselves, and the host keeps it.
    /// </remarks>
    internal static string AllowedHosts(string? chosen, IReadOnlyList<string>? listed = null)
    {
        var hosts = new List<string> { "localhost", "127.0.0.1", "[::1]" };

        foreach (var one in (chosen ?? string.Empty)
                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var host = Uri.TryCreate(one.Replace("://*", "://wildcard", StringComparison.Ordinal)
                                        .Replace("://+", "://wildcard", StringComparison.Ordinal), UriKind.Absolute, out var uri)
                ? uri.Host
                : null;

            if (host is null or "wildcard" or "0.0.0.0" or "[::]")
            {
                hosts.Add(Environment.MachineName);
            }
            else
            {
                hosts.Add(host);
            }
        }

        hosts.AddRange(listed ?? []);

        return string.Join(';', hosts.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Whether an address reaches only this machine.</summary>
    /// <param name="address">The address a host was asked to bind.</param>
    /// <returns><see langword="true"/> when nothing off this machine can reach it.</returns>
    /// <remarks>
    /// Judged by what was written rather than by resolving it, because the warning is about what
    /// the operator asked for. Anything this does not recognise is treated as reachable, so a
    /// spelling nobody anticipated produces a warning that is merely unnecessary rather than a
    /// silence that is wrong.
    /// </remarks>
    internal static bool IsLoopback(string address) =>
        address.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(one =>
                Uri.TryCreate(one, UriKind.Absolute, out var uri)
                && (string.Equals(uri.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase)
                    || (System.Net.IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip))));
}
