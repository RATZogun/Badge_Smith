using System.Diagnostics;
using System.Runtime.InteropServices;
using BadgeSmith.Agent;
using BadgeSmith.Core;

uint appId = 0;
var accountOnly = args.Length > 0 && args[0] == "account";
if (!accountOnly && (args.Length < 1 || !uint.TryParse(args[0], out appId) || appId == 0))
{
    Console.Error.WriteLine("Uso: BadgeSmith.Agent <appId> [--seconds N] [--parent-pid PID] [--stdin-control] [--steam-id ID]");
    Console.Error.WriteLine("     BadgeSmith.Agent <appId> achievements list|unlock|lock [API...] [--language <idioma>]");
    Console.Error.WriteLine("     BadgeSmith.Agent account [--steam-id ID]");
    return (int)AgentExitCode.InvalidArguments;
}

int? seconds = null;
int? parentPid = null;
ulong? expectedSteamId = null;
var stdinControl = false;
var language = "english";
string? achievementsAction = null;
var apiNames = new List<string>();
var first = 1;
if (!accountOnly && args.Length > 2 && args[1] == "achievements" && args[2] is "list" or "unlock" or "lock")
{
    achievementsAction = args[2];
    first = 3;
}

for (var i = first; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--language" when i + 1 < args.Length:
            language = args[i + 1];
            i++;
            break;
        case "--seconds" when i + 1 < args.Length && int.TryParse(args[i + 1], out var s) && s > 0:
            seconds = s;
            i++;
            break;
        case "--parent-pid" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p):
            parentPid = p;
            i++;
            break;
        case "--steam-id" when i + 1 < args.Length && ulong.TryParse(args[i + 1], out var id):
            expectedSteamId = id;
            i++;
            break;
        case "--stdin-control":
            stdinControl = true;
            break;
        case var name when achievementsAction is not null && !name.StartsWith("--", StringComparison.Ordinal):
            apiNames.Add(name);
            break;
    }
}

var libraryPath = SteamClientLibrary.FindPath();
if (libraryPath is null)
{
    Console.Error.WriteLine("ERRO steamclient não encontrado: a Steam está instalada?");
    return (int)AgentExitCode.SteamNotInstalled;
}

if (accountOnly)
{
    NativeEnvironment.Unset("SteamAppId");
    NativeEnvironment.Unset("SteamGameId");
}
else
{
    NativeEnvironment.Set("SteamAppId", appId.ToString());
    NativeEnvironment.Set("SteamGameId", appId.ToString());
}

SteamClientLibrary.AddDependencyFolder(libraryPath);

SteamClient opened;
try
{
    opened = SteamClient.Open(libraryPath);
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine($"ERRO {error.Message}");
    return (int)AgentExitCode.UnsupportedSteam;
}
catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
{
    Console.Error.WriteLine($"ERRO o steamclient em {libraryPath} não pôde ser carregado: a instalação da Steam está íntegra?");
    return (int)AgentExitCode.SteamNotInstalled;
}

using var client = opened;

if (!client.Connect())
{
    if (SteamInstall.IsRunning())
    {
        if (accountOnly)
        {
            Console.Error.WriteLine("ERRO a Steam não está logada.");
            return (int)AgentExitCode.SteamNotLoggedOn;
        }

        Console.Error.WriteLine($"ERRO a Steam recusou o jogo {appId}: ele não está disponível para esta conta.");
        return (int)AgentExitCode.GameNotAvailable;
    }

    Console.Error.WriteLine("ERRO não foi possível conectar ao usuário da Steam: a Steam está aberta e logada?");
    return (int)AgentExitCode.SteamNotRunning;
}

switch (client.IsLoggedOn())
{
    case null:
        Console.Error.WriteLine($"ERRO versão da interface SteamUser não suportada por esta Steam ({client.Version}).");
        return (int)AgentExitCode.UnsupportedSteam;
    case false:
        Console.Error.WriteLine("ERRO a Steam não está logada.");
        return (int)AgentExitCode.SteamNotLoggedOn;
}

if (expectedSteamId is { } expected && client.GetSteamId() is { } loggedSteamId && loggedSteamId != expected)
{
    Console.Error.WriteLine($"ERRO a Steam está logada na conta {loggedSteamId}, mas a sessão web é da conta {expected}.");
    return (int)AgentExitCode.WrongAccount;
}

if (accountOnly)
{
    return (int)AgentExitCode.Stopped;
}

var steamAppId = client.GetAppId();
if (steamAppId is null)
{
    Console.Error.WriteLine($"ERRO versão da interface SteamUtils não suportada por esta Steam ({client.Version}).");
    return (int)AgentExitCode.UnsupportedSteam;
}

if (steamAppId != appId)
{
    Console.Error.WriteLine($"ERRO a Steam registrou o appId {steamAppId} em vez de {appId}.");
    return (int)AgentExitCode.WrongAppId;
}

if (achievementsAction is not null)
{
    return AchievementCommands.Run(client, appId, achievementsAction, apiNames, language);
}

using var cancel = seconds is { } limit ? new CancellationTokenSource(TimeSpan.FromSeconds(limit)) : new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    cancel.Cancel();
});

if (parentPid is { } pid)
{
    _ = Task.Run(async () =>
    {
        while (!cancel.IsCancellationRequested)
        {
            if (!IsRunning(pid))
            {
                cancel.Cancel();
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    });
}

if (stdinControl)
{
    _ = Task.Run(() =>
    {
        while (Console.In.ReadLine() is { } line)
        {
            if (line.Trim() == "stop")
            {
                break;
            }
        }

        cancel.Cancel();
    });
}

Console.WriteLine($"READY {appId}");

try
{
    await Task.Delay(Timeout.Infinite, cancel.Token);
}
catch (OperationCanceledException)
{
}

Console.WriteLine($"STOPPED {appId}");
return (int)AgentExitCode.Stopped;

static bool IsRunning(int pid)
{
    try
    {
        using var process = Process.GetProcessById(pid);
        return !process.HasExited;
    }
    catch (ArgumentException)
    {
        return false;
    }
}
