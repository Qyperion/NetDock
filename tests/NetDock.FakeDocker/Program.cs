using System.Collections;
using System.Diagnostics;

// Stands in for the docker command in the unit tests. The last argument is a directory of the test, as the context of a build
// is. The program writes there what it was started with and does what the files there tell it:
//   error.txt, output.txt   go to its standard error and then to its standard output
//   exit-code.txt           is its exit code instead of 0
//   hang                    it starts a child, and both run until they are killed or the file is gone, each with a lock file open
//   leave                   it ends and leaves such a child behind
//   orphan                  the same, but the child is not in its tree
// Like docker build, it writes the id of the image into the file after --iidfile. Here the tag is in the id.
var directory = args[^1];
if (args is ["child", _])
{
    Hang("child.lock");
    return 0;
}

if (args is ["parent of an orphan", _])
{
    Start("child");
    return 0;
}

File.WriteAllText(InDirectory($"{Environment.ProcessId}.arguments"), string.Join('\0', args));
File.WriteAllText(
    InDirectory($"{Environment.ProcessId}.environment"),
    string.Join('\0', Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(v => $"{v.Key}={v.Value}")));

if (args is [_, "--iidfile", var idFile, ..])
    File.WriteAllText(idFile, $"id of {args[Array.IndexOf(args, "--tag") + 1]}");

// Waits like a question to the user, unless the input has ended.
Console.In.ReadToEnd();

Copy("error.txt", Console.OpenStandardError());
Copy("output.txt", Console.OpenStandardOutput());
if (File.Exists(InDirectory("hang")))
{
    Start("child");
    Hang("parent.lock");
}

if (File.Exists(InDirectory("leave")))
    Start("child");

if (File.Exists(InDirectory("orphan")))
    Start("parent of an orphan").WaitForExit();

return File.Exists(InDirectory("exit-code.txt")) ? int.Parse(File.ReadAllText(InDirectory("exit-code.txt"))) : 0;

string InDirectory(string name) => Path.Combine(directory, name);

Process Start(string role) => Process.Start(Environment.ProcessPath!, [role, directory]);

void Copy(string name, Stream output)
{
    if (File.Exists(InDirectory(name)))
        output.Write(File.ReadAllBytes(InDirectory(name)));
}

void Hang(string lockFile)
{
    using var running = File.Open(InDirectory(lockFile), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    var end = DateTime.UtcNow + TimeSpan.FromMinutes(2);
    while (DateTime.UtcNow < end && ((string[])["hang", "leave", "orphan"]).Any(f => File.Exists(InDirectory(f))))
        Thread.Sleep(50);
}
