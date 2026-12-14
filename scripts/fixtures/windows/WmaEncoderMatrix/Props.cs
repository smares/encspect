// The encoder's properties as the documentation lists them (https://learn.microsoft.com/en-us/windows/win32/medfound/windowsmediaaudioencoder and the page of each property):
// the type, the codecs it applies to (S Standard, P Professional, L Lossless) and whether it is read/write (rw), read-only (r) or write-only (w). The keys come from Keys.g.cs.
using System.Runtime.InteropServices;

namespace WmaEncoderMatrix;

public enum Vt { Bool, I4, U4, R4, Bstr, Blob }

public sealed record PropDef(string Name, Vt Type, string Codecs, string Access, string Note = "")
{
    public string Key => "MFPKEY_" + Name;
    public bool AppliesTo(char codec) => Codecs.Contains(codec);
}

public static class Props
{
    public static readonly PropDef[] All =
    {
        new("AVGCONSTRAINED", Vt.Bool, "SPL", "rw"),
        new("BMAX", Vt.I4, "SP", "rw", "read only after encoding"),
        new("CHECKDATACONSISTENCY2P", Vt.Bool, "SPL", "r", "the property's page says read-write"),
        new("CONSTRAINDECLATENCY", Vt.Bool, "SPL", "rw"),
        new("CONSTRAINENCCOMPLEXITY", Vt.Bool, "SPL", "rw"),
        new("CONSTRAINENCLATENCY", Vt.Bool, "SPL", "rw"),
        new("CONSTRAIN_ENUMERATED_VBRQUALITY", Vt.Bool, "SPL", "rw"),
        new("DECODERCOMPLEXITYPROFILE", Vt.Bstr, "SPL", "r", "read only after encoding"),
        new("DESIRED_VBRQUALITY", Vt.U4, "SPL", "w"),
        new("DYN_ALLOW_NOISESUB", Vt.Bool, "SPL", "rw"),
        new("DYN_ALLOW_PCMRANGELIMITING", Vt.Bool, "SPL", "rw"),
        new("DYN_BANDTRUNC_BWCEIL", Vt.R4, "SPL", "rw"),
        new("DYN_BANDTRUNC_BWFLOOR", Vt.R4, "SPL", "rw"),
        new("DYN_BANDTRUNC_QCEIL", Vt.R4, "SPL", "rw"),
        new("DYN_BANDTRUNC_QFLOOR", Vt.R4, "SPL", "rw"),
        new("DYN_BANDTRUNCATION", Vt.Bool, "SPL", "rw"),
        new("DYN_SIMPLEMASK", Vt.Bool, "SPL", "rw"),
        new("DYN_STEREO_PREPROC", Vt.Bool, "SPL", "rw"),
        new("DYN_VBR_BAVG", Vt.I4, "SPL", "rw"),
        new("DYN_VBR_RAVG", Vt.I4, "SPL", "rw"),
        new("ENCCOMPLEXITY", Vt.U4, "SPL", "rw"),
        new("ENDOFPASS", Vt.Bool, "SP", "w", "not set: no pass is encoded"),
        new("ENHANCED_WMA", Vt.U4, "PL", "rw", "the codec table says Professional, the property's page says Lossless; set for all three"),
        new("MAXDECLATENCYMS", Vt.U4, "SPL", "w"),
        new("MAXENCLATENCYMS", Vt.U4, "SPL", "w"),
        new("MOST_RECENTLY_ENUMERATED_VBRQUALITY", Vt.U4, "SPL", "r"),
        new("PASSESRECOMMENDED", Vt.I4, "SPL", "r"),
        new("PASSESUSED", Vt.I4, "SPL", "rw"),
        new("PEAKCONSTRAINED", Vt.Bool, "SP", "rw"),
        new("PREFERRED_FRAMESIZE", Vt.U4, "P", "rw"),
        new("REQUESTING_A_FRAMESIZE", Vt.Bool, "P", "rw"),
        new("RMAX", Vt.I4, "SP", "rw", "read only after encoding"),
        new("STAT_BAVG", Vt.I4, "SPL", "r"),
        new("STAT_BMAX", Vt.I4, "SPL", "r"),
        new("STAT_RAVG", Vt.I4, "SPL", "r"),
        new("STAT_RMAX", Vt.I4, "SPL", "r"),
        new("VBRENABLED", Vt.Bool, "SPL", "rw"),
        new("WMADRC_AVGREF", Vt.I4, "SPL", "r"),
        new("WMADRC_PEAKREF", Vt.I4, "SPL", "r"),
        new("WMAENC_AVGBYTESPERSEC", Vt.I4, "SPL", "r"),
        new("WMAENC_BUFFERLESSCBR", Vt.Bool, "SPL", "rw"),
        new("WMAENC_GENERATE_DRC_PARAMS", Vt.Bool, "SPL", "rw"),
        new("WMAENC_ORIGWAVEFORMAT", Vt.Blob, "SP", "rw"),
        new("WMAENC_RTSPDIF", Vt.Bool, "P", "rw"),
    };

    // Reading these before the encoding ends tells the encoder the session is over (the pages of MFPKEY_BMAX and MFPKEY_RMAX).
    public static readonly HashSet<string> OnlyAfter = new() { "BMAX", "RMAX" };

    private static readonly Dictionary<string, PropertyKey> Keymap = BuildKeys();

    private static Dictionary<string, PropertyKey> BuildKeys()
    {
        var map = new Dictionary<string, PropertyKey>();
        foreach (var (name, guid, pid) in Keys.All)
        {
            map[name] = new PropertyKey { Fmtid = guid, Pid = pid };
        }

        return map;
    }

    public static bool TryKey(PropDef def, out PropertyKey key) => Keymap.TryGetValue(def.Key, out key);

    public static PropDef Get(string name) => All.First(p => p.Name == name);

    public static PropVariant Make(PropDef def, object value)
    {
        var v = new PropVariant();
        switch (def.Type)
        {
            case Vt.Bool:
                v.Vt = 11;
                v.Data = (bool)value ? -1 : 0;
                break;
            case Vt.I4:
                v.Vt = 3;
                v.Data = Convert.ToInt32(value);
                break;
            case Vt.U4:
                v.Vt = 19;
                v.Data = Convert.ToUInt32(value);
                break;
            case Vt.R4:
                v.Vt = 4;
                v.Data = BitConverter.SingleToInt32Bits(Convert.ToSingle(value)) & 0xFFFFFFFFL;
                break;
            case Vt.Blob:
                var bytes = (byte[])value;
                IntPtr array = Native2.SafeArrayCreateVector(17, 0, (uint)bytes.Length);
                Native2.SafeArrayAccessData(array, out IntPtr data);
                Marshal.Copy(bytes, 0, data, bytes.Length);
                Native2.SafeArrayUnaccessData(array);
                v.Vt = 0x2011;
                v.Data = array.ToInt64();
                break;
            default:
                throw new InvalidOperationException(def.Name + " is not set from a value");
        }

        return v;
    }

    // The value as the record shows it: booleans, numbers, strings; a byte array as hex; anything else as its type and raw words.
    public static object? Read(PropVariant v)
    {
        switch (v.Vt)
        {
            case 0:
            case 1:
                return null;
            case 11:
                return (short)v.Data != 0;
            case 2:
                return (short)v.Data;
            case 3:
                return (int)v.Data;
            case 19:
                return (uint)v.Data;
            case 4:
                return (double)BitConverter.Int32BitsToSingle((int)v.Data);
            case 8:
                return Marshal.PtrToStringBSTR((IntPtr)v.Data);
            case 0x2011:
                var array = (IntPtr)v.Data;
                if (Native2.SafeArrayGetUBound(array, 1, out int upper) < 0 || Native2.SafeArrayAccessData(array, out IntPtr data) < 0)
                {
                    return "array";
                }

                var bytes = new byte[upper + 1];
                Marshal.Copy(data, bytes, 0, bytes.Length);
                Native2.SafeArrayUnaccessData(array);
                return "hex:" + Convert.ToHexString(bytes).ToLowerInvariant();
            default:
                return $"vt {v.Vt}: {v.Data:x16} {v.Data2:x16}";
        }
    }
}
