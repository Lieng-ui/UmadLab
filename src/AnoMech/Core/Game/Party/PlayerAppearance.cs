using System;
using System.Buffers.Binary;

namespace AnoMech.Core.Game.Party;

// Value-equatable snapshot of a player's customize, equipment, weapons, facewear, and display
// flags, serialized as a canonical 98-byte Base64 string so PartyMemberPreset and PuppetSlot keep
// structural equality across resets and chain stages.
public sealed record PlayerAppearance(string Data)
{
    public const int BinaryLength = 98;
    public const int MaxEncodedLength = 256;

    private const byte FormatVersion = 1;
    private const int CustomizeLength = 26;
    private const int EquipmentSlots = 10;

    private const int OffsetVersion = 0;
    private const int OffsetCustomize = 1;
    private const int OffsetEquipment = 27;
    private const int OffsetMainHand = 77;
    private const int OffsetOffHand = 85;
    private const int OffsetGlasses0 = 93;
    private const int OffsetGlasses1 = 95;
    private const int OffsetFlags = 97;

    public const byte FlagHatHidden = 0x01;
    public const byte FlagWeaponHidden = 0x02;
    public const byte FlagVisorToggled = 0x04;
    public const byte FlagVieraEarsHidden = 0x08;

    public static bool IsValidCustomize(ReadOnlySpan<byte> customize)
    {
        if (customize.Length != CustomizeLength) return false;
        var race = customize[0];
        var sex = customize[1];
        var bodyType = customize[2];
        var tribe = customize[4];
        if (race is < 1 or > 8) return false;
        if (sex > 1) return false;
        if (bodyType != 1) return false;
        var firstTribe = (race - 1) * 2 + 1;
        return tribe == firstTribe || tribe == firstTribe + 1;
    }

    public static PlayerAppearance? Encode(
        ReadOnlySpan<byte> customize,
        ReadOnlySpan<(ushort Id, byte Variant, byte Stain0, byte Stain1)> equipment,
        ulong mainHand,
        ulong offHand,
        ushort glasses0,
        ushort glasses1,
        bool isHatHidden,
        bool isWeaponHidden,
        bool isVisorToggled,
        bool vieraEarsHidden)
    {
        if (!IsValidCustomize(customize) || equipment.Length != EquipmentSlots) return null;

        Span<byte> buf = stackalloc byte[BinaryLength];
        buf[OffsetVersion] = FormatVersion;
        customize.CopyTo(buf.Slice(OffsetCustomize, CustomizeLength));

        for (var i = 0; i < EquipmentSlots; i++)
        {
            var slotOffset = OffsetEquipment + i * 5;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(slotOffset, 2), equipment[i].Id);
            buf[slotOffset + 2] = equipment[i].Variant;
            buf[slotOffset + 3] = equipment[i].Stain0;
            buf[slotOffset + 4] = equipment[i].Stain1;
        }

        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(OffsetMainHand, 8), mainHand);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(OffsetOffHand, 8), offHand);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(OffsetGlasses0, 2), glasses0);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(OffsetGlasses1, 2), glasses1);

        byte flags = 0;
        if (isHatHidden) flags |= FlagHatHidden;
        if (isWeaponHidden) flags |= FlagWeaponHidden;
        if (isVisorToggled) flags |= FlagVisorToggled;
        if (vieraEarsHidden) flags |= FlagVieraEarsHidden;
        buf[OffsetFlags] = flags;

        return new PlayerAppearance(Convert.ToBase64String(buf));
    }

    public static bool TryParse(string? data, out PlayerAppearance? appearance)
    {
        appearance = null;
        if (string.IsNullOrEmpty(data) || data.Length > MaxEncodedLength) return false;
        Span<byte> buf = stackalloc byte[BinaryLength];
        if (!TryDecodeBuffer(data, buf)) return false;
        appearance = new PlayerAppearance(Convert.ToBase64String(buf));
        return true;
    }

    public bool TryDecode(Span<byte> destination)
        => destination.Length >= BinaryLength && TryDecodeBuffer(Data, destination[..BinaryLength]);

    public (bool IsHatHidden, bool IsWeaponHidden, bool IsVisorToggled, bool VieraEarsHidden) GetFlags()
    {
        Span<byte> buf = stackalloc byte[BinaryLength];
        if (!TryDecode(buf)) return default;
        var flags = buf[OffsetFlags];
        return (
            (flags & FlagHatHidden) != 0,
            (flags & FlagWeaponHidden) != 0,
            (flags & FlagVisorToggled) != 0,
            (flags & FlagVieraEarsHidden) != 0);
    }

    public bool NeedsPostSpawnFlags
    {
        get
        {
            var (isHatHidden, isWeaponHidden, isVisorToggled, vieraEarsHidden) = GetFlags();
            return isWeaponHidden || (!isHatHidden && isVisorToggled) || vieraEarsHidden;
        }
    }

    private static bool TryDecodeBuffer(string? data, Span<byte> buf)
    {
        if (string.IsNullOrEmpty(data) || data.Length > MaxEncodedLength) return false;
        if (!Convert.TryFromBase64String(data, buf, out var written) || written != BinaryLength) return false;
        return buf[OffsetVersion] == FormatVersion && IsValidCustomize(buf.Slice(OffsetCustomize, CustomizeLength));
    }
}
