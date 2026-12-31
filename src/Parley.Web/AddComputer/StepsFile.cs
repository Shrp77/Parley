using System.Globalization;
using System.Text;

namespace Parley.Web.AddComputer;

/// <summary>The steps on the new computer as plain text, for somebody who reads the page on another one (feature 083, Story 3).</summary>
public static class StepsFile
{
    /// <summary>Writes the steps.</summary>
    /// <param name="title">What the text is for.</param>
    /// <param name="steps">Each step's number and words.</param>
    /// <returns>The text. It holds no password and no key.</returns>
    public static string Write(string title, IEnumerable<(int Number, StepText Text)> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var text = new StringBuilder().AppendLine(title).AppendLine(new string('=', title.Length));

        foreach (var (number, step) in steps)
        {
            var head = $"Step {number}: {step.Name}";
            _ = text.AppendLine().AppendLine().AppendLine(head).AppendLine(new string('-', head.Length));

            foreach (var (part, at) in step.Parts.Select((part, at) => (part, at + 1)))
            {
                _ = text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"{at}. {part.Title}").AppendLine();

                foreach (var words in part.Words)
                {
                    _ = text.AppendLine(Marked.Plain(words));
                }

                All(text, part.Do);
            }

            All(text, step.After);
        }

        return text.ToString();
    }

    private static void All(StringBuilder text, IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            _ = text.AppendLine();
            One(text, block);
        }
    }

    private static void One(StringBuilder text, Block block)
    {
        void Lines(string title, IEnumerable<string> lines)
        {
            _ = text.AppendLine(title).AppendLine();

            foreach (var line in lines)
            {
                _ = text.Append("    ").AppendLine(line);
            }
        }

        switch (block)
        {
            case Typed typed:
                Lines($"Paste in {typed.Program}{(typed.Here ? ", on the computer Parley runs on" : string.Empty)}:", typed.Lines);
                break;
            case Prints prints:
                Lines(prints.Title + ":", prints.Lines);
                break;
            case IntoFile file:
                Lines($"Into the file {file.File}:", file.Lines);
                break;
            case Allows allows:
                Lines("These lines allow:", allows.Things.Select(thing => "- " + Marked.Plain(thing)));
                break;
            case Says says:
                _ = text.AppendLine(Marked.Plain(says.Text));
                break;
            case Mind mind:
                _ = text.AppendLine(Marked.Plain(mind.Text));
                break;
            case Heading heading:
                _ = text.AppendLine(heading.Text);
                break;
            case RightWhen right:
                _ = text.AppendLine("Right when: " + Marked.Plain(right.Text));
                break;
            case Trouble trouble:
                _ = text.AppendLine("You see: " + trouble.Sees).AppendLine($"{trouble.Title}. {Marked.Plain(trouble.Text)}");
                break;
            case Folded folded:
                _ = text.AppendLine(folded.Title.ToUpperInvariant());
                All(text, folded.Inside);
                break;
            default:
                // What the page asks for. Its answers are in the lines already.
                _ = text.Remove(text.Length - Environment.NewLine.Length, Environment.NewLine.Length);
                break;
        }
    }
}
