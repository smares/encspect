using Encspect.Formats.MonkeysAudio.Decoding;

namespace Encspect.Tests.Formats.MonkeysAudio;

// How the values of the predictors become samples, where the SDK's checks of a sample's range apply (Prepare.cpp, CPrepare::Unprepare).
public class MonkeysAudioUnprepareTests
{
    private static void Write(int channels, int bits, params int[] values)
    {
        var unprepare = new Unprepare(channels, bits);
        var samples = new int[channels];
        var bytes = new byte[channels * (bits / 8)];
        unprepare.Write(values, 0, 1, samples, bytes);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 2)]
    [InlineData(5, 4)]
    [InlineData(6, 0)]
    [InlineData(6, 2)]
    [InlineData(6, 3)]
    [InlineData(6, 4)]
    [InlineData(8, 2)]
    [InlineData(8, 3)]
    public void ASampleOfSixteenBitsThatDoesNotFitKeepsItsValueAndItsLowBytes(int channels, int channel)
    {
        // The frame decoder confines the value to the depth and reports it; the bytes, which the CRC covers, hold the low bits.
        var values = new int[channels];
        values[channel] = 40000;
        var samples = new int[channels];
        var bytes = new byte[channels * 2];
        new Unprepare(channels, 16).Write(values, 0, 1, samples, bytes);

        Assert.Equal(40000, samples[channel]);
        Assert.Equal(unchecked((short)40000), System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(channel * 2)));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    public void TheSeventhChannelOfSevenChannelsIsAPlainSample(int bits)
    {
        // SDK 13.44 codes channel 6 of a seven-channel file (Prepare.cpp: nStartChannel is 6); before it, that channel was never stored.
        var values = new[] { 0, 0, 0, 0, 0, 0, 1234 };
        var samples = new int[7];
        var bytes = new byte[7 * (bits / 8)];
        new Unprepare(7, bits).Write(values, 0, 1, samples, bytes);
        Assert.Equal(1234, samples[6]);
        Assert.Equal(1234 & 0xFF, bytes[6 * (bits / 8)]);
        Assert.Equal(1234 >> 8, bytes[(6 * (bits / 8)) + 1]);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void TheChannelsOfAFileOf8BitsAndMoreThanTwoChannelsAreAllPlainSamples(int channels)
    {
        // Prepare.cpp pairs the channels of 8-bit audio only for two channels; here a value of the first channels is not combined with its neighbor.
        var values = new int[channels];
        values[0] = 40;
        values[1] = 10;
        var samples = new int[channels];
        var bytes = new byte[channels];
        new Unprepare(channels, 8).Write(values, 0, 1, samples, bytes);
        Assert.Equal(40, samples[0]);
        Assert.Equal(10, samples[1]);
        Assert.Equal(168, bytes[0]);
        Assert.Equal(138, bytes[1]);
    }
}
