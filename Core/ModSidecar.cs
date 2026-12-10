using System.Text;

namespace RentAndRuin.Core;

/// <summary>
/// A Meitou code mod's file in a save (<c>meitou-mods/&lt;mod id&gt;.dat</c>, Meitou docs/formats/save.md "Mod data"): the magic <c>MTMD</c>
/// (uint32 0x444D544D), the format (int32 1), the entry count (int32), then per entry the system name (a 7-bit length-prefixed UTF-8 string, as
/// <see cref="BinaryWriter"/> writes it), the data length (int32) and the data. Little-endian.
/// </summary>
/// <remarks>
/// Meitou's import ("Import game") builds a new save without any mod's file, so a mod starts empty there. Rent &amp; Ruin reads its own entry back
/// from the imported save's folder with this (RentSystem.Ready), so leases, debts and the impound come along with the houses.
/// </remarks>
public static class ModSidecar
{
    const uint Magic = 0x444D544D;   // "MTMD"
    const int Format = 1;

    /// <summary>The data of the entry named <paramref name="name"/>; null when the file has none. Throws <see cref="InvalidDataException"/> for a
    /// file that is not one.</summary>
    public static byte[]? Entry(byte[] file, string name)
    {
        using var r = new BinaryReader(new MemoryStream(file, writable: false), Encoding.UTF8);
        try
        {
            if (r.ReadUInt32() != Magic) throw new InvalidDataException("not a Meitou mod save file");
            int format = r.ReadInt32();
            if (format != Format) throw new InvalidDataException($"mod save file format {format}, this mod reads {Format}");
            int count = r.ReadInt32();
            if (count < 0) throw new InvalidDataException($"bad entry count {count}");
            for (int i = 0; i < count; i++)
            {
                string n = r.ReadString();
                int length = r.ReadInt32();
                if (length < 0 || length > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException($"entry '{n}' has a bad length");
                var data = r.ReadBytes(length);
                if (n == name) return data;
            }

            return null;
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("mod save file cut short", e);
        }
    }

    /// <summary>A file as the game writes it (for the tests and the check program).</summary>
    public static byte[] Write(IReadOnlyList<(string Name, byte[] Data)> entries)
    {
        using var m = new MemoryStream();
        using (var w = new BinaryWriter(m, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(Format);
            w.Write(entries.Count);
            foreach (var (name, data) in entries)
            {
                w.Write(name);
                w.Write(data.Length);
                w.Write(data);
            }
        }

        return m.ToArray();
    }
}
