using MetrolistManager.Core;

// Checks a portable Metrolist Desktop ZIP with the same rules the manager applies before installing it.
if (args.Length != 3)
{
    await Console.Error.WriteLineAsync("usage: ValidatePayload <archive.zip> <version> <x64|arm64>");
    return 2;
}
try
{
    using var archive = PayloadArchive.Open(args[0], args[1], TargetArchitectures.Parse(args[2]));
    archive.Verify();
}
catch (ManagerException error)
{
    await Console.Error.WriteLineAsync(error.Message);
    return 1;
}
Console.WriteLine("payload is valid");
return 0;
