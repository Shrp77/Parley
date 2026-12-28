using System.Text;
using System.Text.RegularExpressions;

namespace Parley.Headless;

/// <summary>The end of what an agent's process wrote to standard error, with what may be a credential left out.</summary>
/// <remarks>
/// <para>
/// <b>It is a program's own text, written to a person's terminal and not to a log</b>, so it can hold a credential, and
/// Parley never logs one (SPEC.md §12). Nothing says where one is, so what is kept is decided by what is plainly not one,
/// and everything else is left out: losing a useful word costs a person a second look, and keeping a secret cannot be undone.
/// </para>
/// <list type="bullet">
/// <item>A line that names a credential is left out whole, and so is the line after it, which is where a program puts one
/// it introduced.</item>
/// <item>On any other line a word is kept only if it is made of ordinary words and short numbers, alone or joined as a path,
/// a flag or a file name is. A mix of letters and digits, a long run, and anything holding <c>=</c>, <c>@</c>, <c>?</c>,
/// <c>&amp;</c>, <c>%</c> or <c>+</c> is replaced by <see cref="Withheld"/>.</item>
/// </list>
/// <para>
/// <b>What this cannot see</b>: a credential made only of ordinary words, on a line that does not say it is one.
/// </para>
/// <para>
/// Each line is judged as it ends and only the judged text is kept, so nothing that was left out stays in memory. A line
/// that never ends takes no more than <see cref="LongestLine"/> characters.
/// </para>
/// </remarks>
internal sealed partial class StderrTail
{
    /// <summary>What stands where words were left out of a line.</summary>
    internal const string Withheld = "[…]";

    /// <summary>What stands for a line that was left out whole.</summary>
    internal const string WithheldLine = "[a line left out: it may hold a credential]";

    /// <summary>How many lines are kept: the last ones, because a program says why it stopped just before it stops.</summary>
    internal const int MostLines = 10;

    /// <summary>How much of one line is kept.</summary>
    internal const int MostOfALine = 200;

    /// <summary>How much of one line is read. A line is judged from its start, so what is past this is dropped and never judged
    /// on its own.</summary>
    internal const int LongestLine = 1000;

    private const int LongestWord = 32;
    private const int LongestNumber = 5;
    private const int MostHumps = 4;

    private static readonly string[] Names =
    [
        "password", "passwd", "passphrase", "passcode", "pwd", "secret", "token", "credential", "bearer", "authoriz",
        "authoris", "cookie", "key", "jwt",
    ];

    private static readonly string[] NamesAsAWord = ["auth", "pin", "otp", "pass"];

    private readonly Lock _lock = new();
    private readonly Queue<string> _lines = new();
    private readonly StringBuilder _line = new();
    private bool _cut;
    private bool _afterAName;

    /// <summary>Takes what was read, wherever a line ends in it.</summary>
    /// <param name="read">The text.</param>
    public void Take(ReadOnlySpan<char> read)
    {
        lock (_lock)
        {
            foreach (var letter in read)
            {
                if (letter is '\n' or '\r')
                {
                    EndLine();
                }
                else if (_line.Length < LongestLine)
                {
                    _ = _line.Append(letter);
                }
                else
                {
                    _cut = true;
                }
            }
        }
    }

    /// <summary>Takes a last line that did not end, once there is nothing more to read.</summary>
    public void End()
    {
        lock (_lock)
        {
            EndLine();
        }
    }

    /// <summary>The last lines, oldest first, safe to put in a log but for the characters that would break its lines.</summary>
    /// <returns>At most <see cref="MostLines"/>, none of them blank.</returns>
    public IReadOnlyList<string> Lines()
    {
        lock (_lock)
        {
            return [.. _lines];
        }
    }

    private void EndLine()
    {
        var text = Colour().Replace(_line.ToString(), string.Empty);
        var cut = _cut;

        _ = _line.Clear();
        _cut = false;

        if (string.IsNullOrWhiteSpace(text))
        {
            // Blank as far as it was looked at: what was cut from it may still have named one.
            _afterAName |= cut;

            return;
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var names = Names.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase))
            || words.Any(word => NamesAsAWord.Contains(Bare(word), StringComparer.OrdinalIgnoreCase));

        _lines.Enqueue(names || _afterAName ? WithheldLine : Kept(words, cut));

        // What was cut from a line was never looked at, so it may have named one.
        _afterAName = names || cut;

        if (_lines.Count > MostLines)
        {
            _ = _lines.Dequeue();
        }
    }

    private static string Kept(string[] words, bool cut)
    {
        var kept = new StringBuilder();
        var withheld = false;

        for (var at = 0; at < words.Length; at++)
        {
            // The last word of a line that was cut is only the start of one.
            var plain = IsPlain(words[at]) && !(cut && at == words.Length - 1);

            if (!plain && withheld)
            {
                continue;
            }

            withheld = !plain;
            _ = kept.Append(kept.Length == 0 ? string.Empty : " ").Append(plain ? words[at] : Withheld);

            if (kept.Length > MostOfALine)
            {
                return kept.ToString(0, MostOfALine) + "…";
            }
        }

        return cut ? kept + " …" : kept.ToString();
    }

    private static string Bare(string word) => word.Trim('\'', '"', '`', '(', ')', '[', ']', '{', '}', '<', '>', ',', '.', ';', ':', '!', '-', '*', '|', '/');

    /// <summary>Whether a word is ordinary words and short numbers, alone or joined as a path, a flag or a file name is.</summary>
    private static bool IsPlain(string word)
    {
        var bare = Bare(word);
        var start = 0;

        for (var at = 0; at <= bare.Length; at++)
        {
            if (at < bare.Length && !IsJoint(bare, at))
            {
                continue;
            }

            if (!IsPlainPiece(bare.AsSpan(start, at - start)))
            {
                return false;
            }

            start = at + 1;
        }

        return true;
    }

    // A colon joins only what follows a drive or a scheme, or a line number: `name:word` is how a login is written.
    private static bool IsJoint(string word, int at) => word[at] switch
    {
        '/' or '\\' or '.' or '_' or '-' or '(' or ')' or '\'' => true,
        ':' => word[at + 1] is '/' or '\\' || char.IsAsciiDigit(word[at + 1]),
        _ => false,
    };

    private static bool IsPlainPiece(ReadOnlySpan<char> piece)
    {
        if (piece.IsEmpty)
        {
            return true;
        }

        if (char.IsAsciiDigit(piece[0]))
        {
            return piece.Length <= LongestNumber && !piece.ContainsAnyExceptInRange('0', '9');
        }

        if (piece.Length > LongestWord)
        {
            return false;
        }

        // Letters only, and not so many small-to-capital changes that it reads as random letters rather than a name.
        var humps = 0;

        for (var at = 0; at < piece.Length; at++)
        {
            if (!char.IsLetter(piece[at]))
            {
                return false;
            }

            humps += at > 0 && char.IsUpper(piece[at]) && char.IsLower(piece[at - 1]) ? 1 : 0;
        }

        return humps < MostHumps;
    }

    [GeneratedRegex(@"\x1b\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex Colour();
}
