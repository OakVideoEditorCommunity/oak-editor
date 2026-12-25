using Oak.Application;
using Xunit;

public class ClientShutdownTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StopOnceEvenOnFailure(bool fail)
    {
        var shutdown = new ClientShutdown();
        var calls = new List<int>();
        bool result = shutdown.Stop(() => calls.Add(1), () =>
        {
            calls.Add(2);
            if (fail) throw new InvalidOperationException("Simulated client failure");
        }, () => calls.Add(3));
        Assert.Equal(!fail, result);
        Assert.Equal(result, shutdown.Stop(() => calls.Add(4)));
        Assert.Equal([1, 2, 3], calls);
    }
}
