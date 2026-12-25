// Constants and GUIDs from public headers (mingw-w64: mfapi.h, mfidl.h, mftransform.h, mferror.h, wtypes.h, icodecapi.h) and the AAC encoder's CLSID
// from Microsoft's documentation of the AAC encoder. The one exception is AacVbrSwitch.
namespace AacFixtures;

public static class Known
{
    public const uint MfVersion = 0x00020070;
    public const uint MfStartupFull = 0;

    public static readonly Guid IidTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    public static readonly Guid IidCodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    public static readonly Guid AacEncoder = new("93af0c51-2275-45d2-a35b-f2ba21caed00");

    // Not documented by Microsoft: the variable bitrate switch of the AAC encoder (ICodecAPI, VT_BOOL), as published in aacmfenc 1.0.0 (MIT license, posted on HydrogenAudio).
    public static readonly Guid AacVbrSwitch = new("e836bb98-fca3-44b6-9a39-24786be41be1");

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid AllSamplesIndependent = new("c9173739-5e56-461c-b713-46fb995cb95f");
    public static readonly Guid AudioChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid AudioRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid AudioAvgBytes = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    public static readonly Guid AudioBlockAlign = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    public static readonly Guid AudioBits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    public static readonly Guid AudioChannelMask = new("55fb5765-644a-4caf-8479-938983bb1588");
    public static readonly Guid UserData = new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");
    public static readonly Guid AacPayloadType = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188");
    public static readonly Guid AacProfileLevel = new("7632f0e6-9538-4d61-acda-ea29c8c14456");

    public static readonly Guid MediaAudio = new("73647561-0000-0010-8000-00aa00389b71");
    public static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    public static readonly Guid TranscodeContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1ca5");
    public static readonly Guid ContainerMpeg4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
    public static readonly Guid ContainerAdts = new("132fd27d-0f02-43de-a301-38fbbbb3834e");

    public const uint MsgDrain = 0x1, MsgBeginStreaming = 0x10000000, MsgEndOfStream = 0x10000002, MsgStartOfStream = 0x10000003;
    public const uint OutProvidesSamples = 0x100;
    public const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xc00d6d72);

    public static string Hr(int hr) => "0x" + ((uint)hr).ToString("X8");
}
