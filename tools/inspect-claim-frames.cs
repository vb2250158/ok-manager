#:project ../src/ScriptManager.Core/ScriptManager.Core.csproj
#:property TargetFramework=net10.0-windows
#:property PlatformTarget=x64
#:property PublishAot=false

using System.Text.Json;
using ScriptManager.Core.Services;

// Read-only local replay diagnostics. No script launch, history write, report or account details.
if (args.Length < 5)
{
    Console.Error.WriteLine("Usage: inspect-claim-frames <private-root> <script-id> <target-key> <native-key-or-dash> <frame> [...]");
    return 2;
}

var paths = new AppPaths(args[0]);
int status = 0;
for (int index = 4; index < args.Length; index++)
{
    var observation = DailyClaimVerifier.InspectFrame(paths, args[1], args[2], args[3] == "-" ? null : args[3], args[index]);
    Console.WriteLine(JsonSerializer.Serialize(new { Mode = "simulation", Index = index - 3, Observation = observation }));
    if (observation is null) status = 1;
}
return status;
