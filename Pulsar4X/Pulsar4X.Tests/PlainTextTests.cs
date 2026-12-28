using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// ImGui's SetTooltip, Text, TextWrapped, TextDisabled, TextColored and BulletText read their text as a printf format, so a '%' in a
/// tooltip ("25% of the main rate" in the mine's mineral [?]) printed garbage. The client shows such text through
/// <see cref="PlainText"/> or <c>ImGui.TextUnformatted</c>. No GUI.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class PlainTextTests
{
    [Test]
    public void Escape_DoublesEachPercent_SoTheFormatPrintsItAsItIs()
    {
        Assert.That(PlainText.Escape("25% of the main rate, 50 %"), Is.EqualTo("25%% of the main rate, 50 %%"));
        Assert.That(PlainText.Escape("no percent"), Is.EqualTo("no percent"));
        Assert.That(PlainText.Escape(null), Is.EqualTo(""));
    }

    /// <summary>
    /// In the client's Interface and Rendering code a format-taking ImGui call gets only a plain string literal with no lone '%';
    /// anything else goes through <see cref="PlainText"/> or <c>ImGui.TextUnformatted</c>.
    /// </summary>
    [Test]
    public void ClientInterface_PassesOnlyPlainLiteralsToImGuiFormatCalls()
    {
        string root = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", ".."));
        var dirs = new[] { Path.Combine(root, "Pulsar4X.Client", "Interface"), Path.Combine(root, "Pulsar4X.Client", "Rendering") }
            .Where(Directory.Exists)
            .ToList();
        if (dirs.Count == 0)
            Assert.Ignore("Client sources not found next to the test output.");

        const string literal = "\"(?:[^\"\\\\%]|\\\\.|%%)*\"";
        var call = new Regex(@"(?<![\w.])ImGui\.(SetTooltip|TextWrapped|TextDisabled|BulletText|Text)\(");
        var plain = new Regex(@"\G\s*" + literal + @"\s*\)");
        var colored = new Regex(@"(?<![\w.])ImGui\.TextColored\(");
        var coloredPlain = new Regex(@"\G[^"";]*,\s*" + literal + @"\s*\)");

        var offenders = new List<string>();
        foreach (var file in dirs.SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories)))
        {
            if (Path.GetFileName(file) == "PlainText.cs")
                continue;
            string text = File.ReadAllText(file);
            var found = call.Matches(text).Where(m => !plain.IsMatch(text, m.Index + m.Length))
                .Concat(colored.Matches(text).Where(m => !coloredPlain.IsMatch(text, m.Index + m.Length)));
            foreach (var m in found)
            {
                int start = text.LastIndexOf('\n', m.Index) + 1;
                string line = text.Substring(start, m.Index - start).TrimStart();
                if (line.StartsWith("//") || line.StartsWith("*"))
                    continue;
                int n = text.Take(m.Index).Count(c => c == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{n}");
            }
        }

        Assert.That(offenders, Is.Empty);
    }
}
