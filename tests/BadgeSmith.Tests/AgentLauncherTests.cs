using BadgeSmith.Core;

namespace BadgeSmith.Tests;

public class AgentLauncherTests
{
    [Fact]
    public async Task ChecksTheAccountWithoutDeclaringAGame()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("badgesmith-");
        try
        {
            var agent = Path.Combine(folder.FullName, "agent.sh");
            await File.WriteAllTextAsync(agent, "#!/bin/sh\necho \"$*\" >&2\nexit 12\n");
            File.SetUnixFileMode(agent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await using var launcher = new AgentLauncher(agent, 42);

            var arguments = await launcher.CheckAccountAsync(CancellationToken.None);

            Assert.Equal("account --steam-id 42", arguments);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
