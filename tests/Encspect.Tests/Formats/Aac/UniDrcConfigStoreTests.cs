using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The store keeps where a block's uniDrcConfig() differs from the one before it, up to a bound, and then closes: no block after a configuration it had to refuse gets a stale one.
public class UniDrcConfigStoreTests
{
    private static MpegDrcConfig Config(int id) => new([(byte)id, (byte)(id >> 8)]);

    [Fact]
    public void ARepeatedConfigurationIsNotNotedAgain()
    {
        var store = new UnitStore();
        for (int i = 0; i < 5000; i++)
        {
            store.NoteUniDrcConfig(i * 10, Config(1));
        }

        Assert.Null(store.UniDrcConfigBefore(0));
        Assert.Equal(Config(1), store.UniDrcConfigBefore(5));
        Assert.Equal(Config(1), store.UniDrcConfigBefore(100000));
    }

    [Fact]
    public void EveryDifferingConfigurationUpToTheBoundIsKept()
    {
        var store = new UnitStore();
        for (int i = 0; i < 1024; i++)
        {
            store.NoteUniDrcConfig(i * 10, Config(i));
        }

        Assert.Equal(Config(1023), store.UniDrcConfigBefore(100000));
        Assert.Equal(Config(500), store.UniDrcConfigBefore(5001));
    }

    [Fact]
    public void ADifferingConfigurationPastTheBoundClosesTheListForEveryLaterBlock()
    {
        var store = new UnitStore();
        for (int i = 0; i < 1024; i++)
        {
            store.NoteUniDrcConfig(i * 10, Config(i));
        }

        store.NoteUniDrcConfig(20000, Config(5000));
        store.NoteUniDrcConfig(20010, Config(1023));

        Assert.Equal(Config(1023), store.UniDrcConfigBefore(20000));
        Assert.Null(store.UniDrcConfigBefore(20001));
        Assert.Null(store.UniDrcConfigBefore(30000));
    }

    [Fact]
    public void TheSameConfigurationPastTheBoundDoesNotCloseTheList()
    {
        var store = new UnitStore();
        for (int i = 0; i < 1024; i++)
        {
            store.NoteUniDrcConfig(i * 10, Config(i));
        }

        store.NoteUniDrcConfig(20000, Config(1023));

        Assert.Equal(Config(1023), store.UniDrcConfigBefore(30000));
    }
}
