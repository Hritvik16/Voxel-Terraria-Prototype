// Assets/CoreEngine/Tests/KeyTableTests.cs
//
// Task 268: the F2 help is drawn from KeyTable, so the table must name exactly
// the keys the play scripts read.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;

public class KeyTableTests
{
    /// The scripts a player's keys are read in: the Playground (not its demos or
    /// the capture rigs) and the screens it adds.
    private static IEnumerable<string> PlayScripts()
    {
        string dir = Path.Combine(Application.dataPath, "Game");
        foreach (string f in Directory.GetFiles(dir, "Playground*.cs"))
        {
            string n = Path.GetFileName(f);
            if (n.StartsWith("PlaygroundCapture") || n.EndsWith("Demo.cs")) continue;
            yield return f;
        }
        foreach (string n in new[] { "Minimap.cs", "DevMap.cs", "SettingsMenu.cs", "PlaytestMenu.cs" })
            yield return Path.Combine(dir, n);
    }

    private static HashSet<KeyCode> CodeKeys()
    {
        var set = new HashSet<KeyCode>();
        foreach (string f in PlayScripts())
        {
            Assert.IsTrue(File.Exists(f), f);
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\bKeyCode\.(\w+)"))
                set.Add((KeyCode)System.Enum.Parse(typeof(KeyCode), m.Groups[1].Value));
        }
        return set;
    }

    [Test]
    public void TableAndCodeNameTheSameKeys()
    {
        var code = CodeKeys();
        var table = new HashSet<KeyCode>(KeyTable.All.SelectMany(e => e.Codes));
        Assert.Greater(code.Count, 20, "the scan found too few keys");
        Assert.IsEmpty(code.Except(table).Select(k => k.ToString()).ToArray(), "keys read in code with no KeyTable row");
        Assert.IsEmpty(table.Except(code).Select(k => k.ToString()).ToArray(), "KeyTable keys no script reads");
    }

    [Test]
    public void EveryRowIsOnTheHelpScreen()
    {
        var groups = new HashSet<string>(KeyTable.LeftGroups.Concat(KeyTable.RightGroups));
        foreach (var e in KeyTable.All)
        {
            Assert.IsTrue(groups.Contains(e.Group), e.Group);
            Assert.IsNotEmpty(e.Keys);
            Assert.IsNotEmpty(e.Action);
        }
    }
}
