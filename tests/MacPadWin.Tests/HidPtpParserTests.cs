using MacPadWin.Input;
using MacPadWin.Models;
using Xunit;

namespace MacPadWin.Tests;

public sealed class HidPtpParserTests
{
    private sealed class FakeHidReportReader : IHidReportReader
    {
        public sealed record ReportData(
            Dictionary<(ushort UsagePage, ushort LinkCollection, ushort Usage), uint> Values,
            Dictionary<(ushort UsagePage, ushort LinkCollection), ushort[]> Usages);

        private readonly Func<byte[], ReportData?> _decoder;

        public FakeHidReportReader(Func<byte[], ReportData?> decoder)
        {
            _decoder = decoder;
        }

        public bool Disposed { get; private set; }

        public bool TryGetUsageValue(ushort usagePage, ushort linkCollection, ushort usage, byte[] report, out uint value)
        {
            ReportData? data = _decoder(report);
            if (data is not null && data.Values.TryGetValue((usagePage, linkCollection, usage), out value))
            {
                return true;
            }

            value = 0;
            return false;
        }

        public bool TryGetUsages(ushort usagePage, ushort linkCollection, byte[] report, out ushort[] activeUsages)
        {
            ReportData? data = _decoder(report);
            if (data is not null && data.Usages.TryGetValue((usagePage, linkCollection), out ushort[]? usages))
            {
                activeUsages = usages;
                return true;
            }

            activeUsages = [];
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    private static HidPtpDescriptor CreateMagicTrackpad2Descriptor(
        int fingerSlots = 5,
        ushort inputReportByteLength = 32,
        bool includePhysicalUnits = true,
        bool includeOptionalCaps = true)
    {
        var valueCaps = new List<HidValueCapInfo>
        {
            new(HidNative.UsagePageDigitizer, 0, 1, HidNative.UsageDigitizerContactCount, HidNative.UsageDigitizerContactCount, 0, 15, 0, 0, 0, 0),
            new(HidNative.UsagePageDigitizer, 0, 1, HidNative.UsageDigitizerScanTime, HidNative.UsageDigitizerScanTime, 0, 65535, 0, 0, 0, 0)
        };

        var buttonCaps = new List<HidButtonCapInfo>
        {
            new(HidNative.UsagePageButton, 0, 1, HidNative.UsageButtonPrimary, HidNative.UsageButtonPrimary)
        };

        uint units = includePhysicalUnits ? 0x11u : 0u;      // cm
        uint unitsExp = includePhysicalUnits ? 0x0Eu : 0u;   // 10^-2 cm = 0.1 mm

        for (ushort lc = 1; lc <= fingerSlots; lc++)
        {
            valueCaps.Add(new HidValueCapInfo(
                HidNative.UsagePageGenericDesktop, lc, 1,
                HidNative.UsageGenericDesktopX, HidNative.UsageGenericDesktopX,
                0, 7612, 0, includePhysicalUnits ? 1600 : 0, units, unitsExp));
            valueCaps.Add(new HidValueCapInfo(
                HidNative.UsagePageGenericDesktop, lc, 1,
                HidNative.UsageGenericDesktopY, HidNative.UsageGenericDesktopY,
                0, 5065, 0, includePhysicalUnits ? 1149 : 0, units, unitsExp));
            valueCaps.Add(new HidValueCapInfo(
                HidNative.UsagePageDigitizer, lc, 1,
                HidNative.UsageDigitizerContactId, HidNative.UsageDigitizerContactId,
                0, 15, 0, 0, 0, 0));

            if (includeOptionalCaps)
            {
                valueCaps.Add(new HidValueCapInfo(
                    HidNative.UsagePageDigitizer, lc, 1,
                    HidNative.UsageDigitizerTipPressure, HidNative.UsageDigitizerTipPressure,
                    0, 255, 0, 0, 0, 0));
                valueCaps.Add(new HidValueCapInfo(
                    HidNative.UsagePageVendorAmt, lc, 1,
                    HidNative.UsageVendorFingerType, HidNative.UsageVendorFingerType,
                    0, 15, 0, 0, 0, 0));
            }

            buttonCaps.Add(new HidButtonCapInfo(
                HidNative.UsagePageDigitizer, lc, 1,
                HidNative.UsageDigitizerTipSwitch, HidNative.UsageDigitizerTipSwitch));
            buttonCaps.Add(new HidButtonCapInfo(
                HidNative.UsagePageDigitizer, lc, 1,
                HidNative.UsageDigitizerConfidence, HidNative.UsageDigitizerConfidence));
        }

        HidPtpDescriptor? descriptor = HidPtpDescriptor.TryCreate(
            HidNative.UsagePageDigitizer,
            HidNative.UsageDigitizerTouchpad,
            inputReportByteLength,
            valueCaps,
            buttonCaps);

        Assert.NotNull(descriptor);
        return descriptor!;
    }

    private static byte[] MakePacket(
        byte reportId,
        int contactCount,
        uint scanTime,
        bool buttonDown,
        params (ushort Link, int Id, uint X, uint Y, bool Tip, bool Confidence, int? Pressure, int? FingerType)[] slots)
    {
        // Encode a deterministic synthetic report buffer decoded by FakeHidReportReader
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(reportId);
        bw.Write(contactCount);
        bw.Write(scanTime);
        bw.Write(buttonDown);
        bw.Write(slots.Length);
        foreach (var s in slots)
        {
            bw.Write(s.Link);
            bw.Write(s.Id);
            bw.Write(s.X);
            bw.Write(s.Y);
            bw.Write(s.Tip);
            bw.Write(s.Confidence);
            bw.Write(s.Pressure ?? -1);
            bw.Write(s.FingerType ?? -1);
        }

        // Pad to at least 32 bytes to satisfy InputReportByteLength
        while (ms.Length < 32)
        {
            bw.Write((byte)0);
        }

        return ms.ToArray();
    }

    private static FakeHidReportReader.ReportData? DecodeSyntheticPacket(byte[] report)
    {
        if (report.Length < 14)
        {
            return null;
        }

        using var ms = new MemoryStream(report);
        using var br = new BinaryReader(ms);
        _ = br.ReadByte(); // reportId
        int contactCount = br.ReadInt32();
        uint scanTime = br.ReadUInt32();
        bool buttonDown = br.ReadBoolean();
        int slotCount = br.ReadInt32();

        var values = new Dictionary<(ushort, ushort, ushort), uint>
        {
            [(HidNative.UsagePageDigitizer, 0, HidNative.UsageDigitizerContactCount)] = unchecked((uint)contactCount),
            [(HidNative.UsagePageDigitizer, 0, HidNative.UsageDigitizerScanTime)] = scanTime
        };

        var usages = new Dictionary<(ushort, ushort), ushort[]>
        {
            [(HidNative.UsagePageButton, 0)] = buttonDown ? [HidNative.UsageButtonPrimary] : []
        };

        for (int i = 0; i < slotCount; i++)
        {
            ushort lc = br.ReadUInt16();
            int id = br.ReadInt32();
            uint x = br.ReadUInt32();
            uint y = br.ReadUInt32();
            bool tip = br.ReadBoolean();
            bool conf = br.ReadBoolean();
            int pressure = br.ReadInt32();
            int fingerType = br.ReadInt32();

            values[(HidNative.UsagePageGenericDesktop, lc, HidNative.UsageGenericDesktopX)] = x;
            values[(HidNative.UsagePageGenericDesktop, lc, HidNative.UsageGenericDesktopY)] = y;
            values[(HidNative.UsagePageDigitizer, lc, HidNative.UsageDigitizerContactId)] = unchecked((uint)id);
            if (pressure >= 0)
            {
                values[(HidNative.UsagePageDigitizer, lc, HidNative.UsageDigitizerTipPressure)] = unchecked((uint)pressure);
            }

            if (fingerType >= 0)
            {
                values[(HidNative.UsagePageVendorAmt, lc, HidNative.UsageVendorFingerType)] = unchecked((uint)fingerType);
            }

            var digUsages = new List<ushort>();
            if (tip) digUsages.Add(HidNative.UsageDigitizerTipSwitch);
            if (conf) digUsages.Add(HidNative.UsageDigitizerConfidence);
            usages[(HidNative.UsagePageDigitizer, lc)] = digUsages.ToArray();
        }

        return new FakeHidReportReader.ReportData(values, usages);
    }

    [Fact]
    public void Descriptor_RejectsNonTouchpadOrMissingFingerCollections()
    {
        HidPtpDescriptor? mouse = HidPtpDescriptor.TryCreate(0x01, 0x02, 16, [], []);
        Assert.Null(mouse);

        var contactCountOnly = new[]
        {
            new HidValueCapInfo(HidNative.UsagePageDigitizer, 0, 1, HidNative.UsageDigitizerContactCount, HidNative.UsageDigitizerContactCount, 0, 5, 0, 0, 0, 0)
        };
        HidPtpDescriptor? noFingers = HidPtpDescriptor.TryCreate(
            HidNative.UsagePageDigitizer,
            HidNative.UsageDigitizerTouchpad,
            16,
            contactCountOnly,
            []);
        Assert.Null(noFingers);
    }

    [Fact]
    public void Descriptor_NormalizesMagicTrackpad2BoundsAndFallbackDimensions()
    {
        HidPtpDescriptor physical = CreateMagicTrackpad2Descriptor(includePhysicalUnits: true);
        Assert.Equal(160.0, physical.SurfaceWidthMm, precision: 3);
        Assert.Equal(114.9, physical.SurfaceHeightMm, precision: 3);
        Assert.Equal(5, physical.FingerCollections.Count);

        HidPtpDescriptor fallback = CreateMagicTrackpad2Descriptor(includePhysicalUnits: false);
        Assert.Equal(100.0, fallback.SurfaceWidthMm, precision: 3);
        Assert.Equal(100.0 * (5065.0 / 7612.0), fallback.SurfaceHeightMm, precision: 3);

        // English linear units (inch * 10^-2): 600 * 25.4 * 0.01 = 152.4 mm
        double mmPerInchCenti = HidPtpDescriptor.GetMmPerPhysicalUnit(0x13, 0x0E);
        Assert.Equal(0.254, mmPerInchCenti, precision: 6);
    }

    [Fact]
    public void ParseReport_NormalizesMagicTrackpad2CoordinatesAndButtonUsages()
    {
        HidPtpDescriptor desc = CreateMagicTrackpad2Descriptor();
        using var parser = new HidPtpParser(desc, new FakeHidReportReader(DecodeSyntheticPacket));

        byte[] report = MakePacket(
            reportId: 1,
            contactCount: 2,
            scanTime: 1000,
            buttonDown: true,
            (1, 0, 0, 0, true, true, 40, 2),
            (2, 1, 7612, 5065, true, true, 85, 3));

        TouchFrame? frame = parser.ParseReport(report, timestampMs: 500);

        Assert.NotNull(frame);
        Assert.Equal(500, frame!.TimestampMs);
        Assert.Equal(1000u, frame.ScanTime);
        Assert.True(frame.ButtonDown);
        Assert.Equal(160.0, frame.SurfaceWidthMm, precision: 3);
        Assert.Equal(114.9, frame.SurfaceHeightMm, precision: 3);
        Assert.Equal(2, frame.Contacts.Count);

        TouchContact first = frame.Contacts[0];
        Assert.Equal(0, first.Id);
        Assert.True(first.Tip);
        Assert.True(first.Confidence);
        Assert.False(first.IsPalm);
        Assert.True(first.IsValidTouch);
        Assert.Equal(0.0, first.X, precision: 6);
        Assert.Equal(0.0, first.Y, precision: 6);
        Assert.Equal(0.0, first.XMm, precision: 6);
        Assert.Equal(0.0, first.YMm, precision: 6);
        Assert.Equal(40, first.Pressure);
        Assert.Equal(2, first.FingerType);

        TouchContact second = frame.Contacts[1];
        Assert.Equal(1, second.Id);
        Assert.Equal(1.0, second.X, precision: 6);
        Assert.Equal(1.0, second.Y, precision: 6);
        Assert.Equal(160.0, second.XMm, precision: 3);
        Assert.Equal(114.9, second.YMm, precision: 3);
    }

    [Fact]
    public void ParseReport_AssemblesHybridMultiReportFrame_AndEmitsZeroContactLiftFrame()
    {
        HidPtpDescriptor desc = CreateMagicTrackpad2Descriptor(fingerSlots: 5);
        using var parser = new HidPtpParser(desc, new FakeHidReportReader(DecodeSyntheticPacket));

        // Packet 1 announces ContactCount = 7 with first 5 slots
        byte[] packet1 = MakePacket(
            reportId: 1,
            contactCount: 7,
            scanTime: 2222,
            buttonDown: false,
            (1, 0, 1000, 1000, true, true, null, null),
            (2, 1, 2000, 1000, true, true, null, null),
            (3, 2, 3000, 1000, true, true, null, null),
            (4, 3, 4000, 1000, true, true, null, null),
            (5, 4, 5000, 1000, true, true, null, null));

        // Continuation packet has ContactCount = 0 and same ScanTime = 2222 with remaining 2 contacts
        byte[] packet2 = MakePacket(
            reportId: 1,
            contactCount: 0,
            scanTime: 2222,
            buttonDown: false,
            (1, 5, 6000, 1000, true, true, null, null),
            (2, 6, 7000, 1000, true, true, null, null));

        Assert.Null(parser.ParseReport(packet1, timestampMs: 10));
        TouchFrame? frame = parser.ParseReport(packet2, timestampMs: 18);

        Assert.NotNull(frame);
        Assert.Equal(2222u, frame!.ScanTime);
        Assert.Equal(7, frame.Contacts.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, frame.Contacts.Select(c => c.Id).ToArray());

        // Fresh 0-contact lift frame emits immediately with 0 contacts
        byte[] liftPacket = MakePacket(reportId: 1, contactCount: 0, scanTime: 2240, buttonDown: false);
        TouchFrame? liftFrame = parser.ParseReport(liftPacket, timestampMs: 25);

        Assert.NotNull(liftFrame);
        Assert.Empty(liftFrame!.Contacts);
        Assert.Equal(2240u, liftFrame.ScanTime);
    }

    [Fact]
    public void ParseReport_StalenessGuardDiscardsDroppedContinuationPacket()
    {
        HidPtpDescriptor desc = CreateMagicTrackpad2Descriptor(fingerSlots: 5);
        using var parser = new HidPtpParser(desc, new FakeHidReportReader(DecodeSyntheticPacket));

        // Packet 1 expects 7 contacts at ScanTime = 3000; continuation packet is lost
        byte[] packet1 = MakePacket(
            reportId: 1,
            contactCount: 7,
            scanTime: 3000,
            buttonDown: false,
            (1, 0, 1000, 1000, true, true, null, null),
            (2, 1, 2000, 1000, true, true, null, null),
            (3, 2, 3000, 1000, true, true, null, null),
            (4, 3, 4000, 1000, true, true, null, null),
            (5, 4, 5000, 1000, true, true, null, null));

        Assert.Null(parser.ParseReport(packet1, timestampMs: 100));

        // Next packet arrives with ContactCount = 0 and a NEW ScanTime = 3050 -> must discard stale pending frame
        byte[] freshLift = MakePacket(reportId: 1, contactCount: 0, scanTime: 3050, buttonDown: false);
        TouchFrame? frame = parser.ParseReport(freshLift, timestampMs: 120);

        Assert.NotNull(frame);
        Assert.Equal(3050u, frame!.ScanTime);
        Assert.Empty(frame.Contacts);
    }

    [Fact]
    public void ParseReport_MalformedShortOrWrongReportId_ReturnsNull()
    {
        HidPtpDescriptor desc = CreateMagicTrackpad2Descriptor(inputReportByteLength: 32);
        using var parser = new HidPtpParser(desc, new FakeHidReportReader(DecodeSyntheticPacket));

        Assert.Null(parser.ParseReport(Array.Empty<byte>()));
        Assert.Null(parser.ParseReport(new byte[10])); // Shorter than InputReportByteLength = 32

        byte[] wrongReportId = MakePacket(reportId: 9, contactCount: 0, scanTime: 100, buttonDown: false);
        Assert.Null(parser.ParseReport(wrongReportId));
    }

    [Fact]
    public void ParseReport_PalmDetection_SetsIsPalmAndInvalidatesTouch()
    {
        HidPtpDescriptor desc = CreateMagicTrackpad2Descriptor();
        using var parser = new HidPtpParser(desc, new FakeHidReportReader(DecodeSyntheticPacket));

        byte[] report = MakePacket(
            reportId: 1,
            contactCount: 3,
            scanTime: 4000,
            buttonDown: false,
            (1, 0, 2000, 2000, true, false, 90, 2), // Confidence == false -> palm
            (2, 1, 3000, 2000, true, true, 90, 6),  // FingerType == 6 -> palm on MT2
            (3, 2, 4000, 2000, true, true, 40, 2)); // Valid finger

        TouchFrame? frame = parser.ParseReport(report, timestampMs: 400);
        Assert.NotNull(frame);
        Assert.Equal(3, frame!.Contacts.Count);

        Assert.True(frame.Contacts[0].IsPalm);
        Assert.False(frame.Contacts[0].IsValidTouch);

        Assert.True(frame.Contacts[1].IsPalm);
        Assert.False(frame.Contacts[1].IsValidTouch);

        Assert.False(frame.Contacts[2].IsPalm);
        Assert.True(frame.Contacts[2].IsValidTouch);
    }

    [Fact]
    public void Reset_And_Dispose_ClearStateAndDisposeReader()
    {
        HidPtpDescriptor desc = CreateMagicTrackpad2Descriptor(fingerSlots: 2);
        var reader = new FakeHidReportReader(DecodeSyntheticPacket);
        var parser = new HidPtpParser(desc, reader);

        byte[] partial = MakePacket(
            reportId: 1,
            contactCount: 3,
            scanTime: 5000,
            buttonDown: false,
            (1, 0, 1000, 1000, true, true, null, null),
            (2, 1, 2000, 1000, true, true, null, null));
        Assert.Null(parser.ParseReport(partial));

        parser.Reset();

        byte[] lift = MakePacket(reportId: 1, contactCount: 0, scanTime: 5000, buttonDown: false);
        TouchFrame? frame = parser.ParseReport(lift);
        Assert.NotNull(frame);
        Assert.Empty(frame!.Contacts);

        parser.Dispose();
        Assert.True(reader.Disposed);
        Assert.Null(parser.ParseReport(lift));
    }
}
