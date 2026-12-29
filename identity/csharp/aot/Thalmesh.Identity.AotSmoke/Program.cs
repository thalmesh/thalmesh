using Thalmesh.Identity.AotSmoke;

if (args.Length != 1)
{
    Console.Error.WriteLine("usage: Thalmesh.Identity.AotSmoke <identity/testdata dir>");
    return 2;
}

var failures = new List<string>();
var rosterChecked = RosterSmoke.Run(args[0], failures);
var sealChecked = SealSmoke.Run(args[0], failures);
var fileChecked = OperatingSystem.IsWindows() ? 0 : FileSmoke.Run(failures);
foreach (var failure in failures)
{
    Console.Error.WriteLine("FAIL " + failure);
}

Console.WriteLine($"roster cases {rosterChecked}, seal and open cases {sealChecked}, key file cases {fileChecked}, failures {failures.Count}");
return failures.Count == 0 ? 0 : 1;
