using Xunit;

namespace ClaudeLauncher.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void Core_assembly_loads()
    {
        Assert.NotNull(typeof(ClaudeLauncher.Core.Paths).Assembly);
    }
}
