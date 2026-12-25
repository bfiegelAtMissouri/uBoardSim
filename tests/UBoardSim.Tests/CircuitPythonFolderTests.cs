// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

public sealed class CircuitPythonFolderTests
{
    [Fact(DisplayName = "CIRCUITPY drive: what a program's folder gives it: settings, libraries, imported modules and packages, and the files and folders its strings name, and nothing else")]
    public void Files()
    {
        string folder = Directory.CreateTempSubdirectory("uboardsim-drive").FullName, project = Path.Combine(folder, "project");
        try
        {
            void Save(string name, string text = "")
            {
                string path = Path.Combine(project, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            Save("code.py", """"
                import time, helper  # don't take "comment.txt"
                from screens.main import show
                """Not "documented.txt" either: it's a text."""
                picture = open("/cat.bmp", "rb")
                for i in range(3):
                    show(f"/images/{i}.bmp", 'it\'s', "/", ".", "..", "../secret.txt", "code.py", "missing.txt")
                names = "/sounds/%d.wav" % 3
                log = open(f"/log{number:02d}.csv", "a"), "%.1f degrees" % 3, f"{name}"
                """");
            Save("helper.py", "TABLE = open('data/table.csv')\n");
            Save("screens/__init__.py");
            Save("screens/main.py", "import colors\ndef show(*names): pass\n");
            string[] others = ["colors.py", "cat.bmp", "images/0.bmp", "images/1.bmp", "sounds/3.wav", "data/table.csv", "lib/word.py", "lib/pack/a.mpy", "settings.toml", "boot.py", "log01.csv", "log02.csv"];
            string[] unrelated = ["comment.txt", "documented.txt", "data/other.csv", "essay.docx", "catalog.csv", "log01.csv.old", "unrelated.py", "../secret.txt"];
            foreach (string name in (string[])[.. others, .. unrelated]) Save(name);

            var files = CircuitPythonFolder.Files(Path.Combine(project, "code.py"));
            Assert.Equal(((string[])[.. others, "helper.py", "screens/__init__.py", "screens/main.py"]).Order(StringComparer.Ordinal),
                files.Select(file => file.Drive).Order(StringComparer.Ordinal));
            Assert.All(files, file => Assert.True(File.Exists(file.Local)));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
