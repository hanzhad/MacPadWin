using System.Runtime.InteropServices;
using MacPadWin.Models;

namespace MacPadWin.Input;

internal sealed record HidValueCapInfo(
    ushort UsagePage,
    ushort LinkCollection,
    byte ReportId,
    ushort UsageMin,
    ushort UsageMax,
    int LogicalMin,
    int LogicalMax,
    int PhysicalMin,
    int PhysicalMax,
    uint Units,
    uint UnitsExp)
{
    public bool MatchesUsage(ushort usage) => usage >= UsageMin && usage <= UsageMax;
}

internal sealed record HidButtonCapInfo(
    ushort UsagePage,
    ushort LinkCollection,
    byte ReportId,
    ushort UsageMin,
    ushort UsageMax)
{
    public bool MatchesUsage(ushort usage) => usage >= UsageMin && usage <= UsageMax;
}

internal sealed record HidAxisInfo(
    ushort LinkCollection,
    int LogicalMin,
    int LogicalMax,
    int LogicalRange,
    double SurfaceSpanMm,
    bool HasPhysicalUnits);

internal sealed record HidFingerCollectionCaps(
    ushort LinkCollection,
    bool HasTipCap,
    bool HasConfidenceCap,
    bool HasContactIdCap,
    bool HasPressureCap,
    bool HasFingerTypeCap);

internal sealed record HidPtpDescriptor(
    ushort InputReportByteLength,
    byte PtpReportId,
    ushort ContactCountLinkCollection,
    ushort ScanTimeLinkCollection,
    bool HasScanTimeCap,
    bool HasButtonDownCap,
    ushort ButtonDownLinkCollection,
    HidAxisInfo AxisX,
    HidAxisInfo AxisY,
    double SurfaceWidthMm,
    double SurfaceHeightMm,
    IReadOnlyList<HidFingerCollectionCaps> FingerCollections)
{
    public static HidPtpDescriptor? TryCreate(
        ushort usagePage,
        ushort usage,
        ushort inputReportByteLength,
        IReadOnlyList<HidValueCapInfo> valueCaps,
        IReadOnlyList<HidButtonCapInfo> buttonCaps)
    {
        if (usagePage != HidNative.UsagePageDigitizer || usage != HidNative.UsageDigitizerTouchpad)
        {
            return null;
        }

        HidValueCapInfo? contactCountCap = valueCaps.FirstOrDefault(v =>
            v.UsagePage == HidNative.UsagePageDigitizer && v.MatchesUsage(HidNative.UsageDigitizerContactCount));
        if (contactCountCap is null)
        {
            return null;
        }

        byte ptpReportId = contactCountCap.ReportId;

        HidValueCapInfo? scanTimeCap = valueCaps.FirstOrDefault(v =>
            v.UsagePage == HidNative.UsagePageDigitizer &&
            v.MatchesUsage(HidNative.UsageDigitizerScanTime) &&
            (ptpReportId == 0 || v.ReportId == ptpReportId));

        HidButtonCapInfo? buttonDownCap = buttonCaps.FirstOrDefault(b =>
            b.UsagePage == HidNative.UsagePageButton &&
            b.MatchesUsage(HidNative.UsageButtonPrimary) &&
            (ptpReportId == 0 || b.ReportId == ptpReportId));

        // Collect all link collections that expose GenericDesktop / X, sorted ascending
        var xCaps = valueCaps
            .Where(v =>
                v.UsagePage == HidNative.UsagePageGenericDesktop &&
                v.MatchesUsage(HidNative.UsageGenericDesktopX) &&
                (ptpReportId == 0 || v.ReportId == ptpReportId))
            .OrderBy(v => v.LinkCollection)
            .ToList();

        if (xCaps.Count == 0)
        {
            return null;
        }

        var fingerCollections = new List<HidFingerCollectionCaps>(xCaps.Count);
        HidValueCapInfo? primaryXCap = null;
        HidValueCapInfo? primaryYCap = null;

        foreach (HidValueCapInfo xCap in xCaps)
        {
            ushort lc = xCap.LinkCollection;
            HidValueCapInfo? yCap = valueCaps.FirstOrDefault(v =>
                v.LinkCollection == lc &&
                v.UsagePage == HidNative.UsagePageGenericDesktop &&
                v.MatchesUsage(HidNative.UsageGenericDesktopY) &&
                (ptpReportId == 0 || v.ReportId == ptpReportId));

            if (yCap is null)
            {
                continue;
            }

            primaryXCap ??= xCap;
            primaryYCap ??= yCap;

            bool hasTip = buttonCaps.Any(b =>
                b.LinkCollection == lc &&
                b.UsagePage == HidNative.UsagePageDigitizer &&
                b.MatchesUsage(HidNative.UsageDigitizerTipSwitch));

            bool hasConfidence = buttonCaps.Any(b =>
                b.LinkCollection == lc &&
                b.UsagePage == HidNative.UsagePageDigitizer &&
                b.MatchesUsage(HidNative.UsageDigitizerConfidence));

            bool hasContactId = valueCaps.Any(v =>
                v.LinkCollection == lc &&
                v.UsagePage == HidNative.UsagePageDigitizer &&
                v.MatchesUsage(HidNative.UsageDigitizerContactId));

            bool hasPressure = valueCaps.Any(v =>
                v.LinkCollection == lc &&
                v.UsagePage == HidNative.UsagePageDigitizer &&
                v.MatchesUsage(HidNative.UsageDigitizerTipPressure));

            bool hasFingerType = valueCaps.Any(v =>
                v.LinkCollection == lc &&
                v.UsagePage == HidNative.UsagePageVendorAmt &&
                v.MatchesUsage(HidNative.UsageVendorFingerType));

            fingerCollections.Add(new HidFingerCollectionCaps(
                lc,
                hasTip,
                hasConfidence,
                hasContactId,
                hasPressure,
                hasFingerType));
        }

        if (fingerCollections.Count == 0 || primaryXCap is null || primaryYCap is null)
        {
            return null;
        }

        HidAxisInfo rawAxisX = BuildAxisInfo(primaryXCap, fallbackSpanMm: 100.0);
        double defaultHeightMm = 100.0 * (BuildLogicalRange(primaryYCap) / (double)rawAxisX.LogicalRange);
        HidAxisInfo rawAxisY = BuildAxisInfo(primaryYCap, fallbackSpanMm: defaultHeightMm);

        double surfaceWidthMm;
        double surfaceHeightMm;
        if (rawAxisX.HasPhysicalUnits && rawAxisY.HasPhysicalUnits)
        {
            surfaceWidthMm = rawAxisX.SurfaceSpanMm;
            surfaceHeightMm = rawAxisY.SurfaceSpanMm;
        }
        else
        {
            surfaceWidthMm = 100.0;
            surfaceHeightMm = Math.Max(1.0, defaultHeightMm);
        }

        return new HidPtpDescriptor(
            InputReportByteLength: inputReportByteLength,
            PtpReportId: ptpReportId,
            ContactCountLinkCollection: contactCountCap.LinkCollection,
            ScanTimeLinkCollection: scanTimeCap?.LinkCollection ?? 0,
            HasScanTimeCap: scanTimeCap is not null,
            HasButtonDownCap: buttonDownCap is not null,
            ButtonDownLinkCollection: buttonDownCap?.LinkCollection ?? 0,
            AxisX: rawAxisX with { SurfaceSpanMm = surfaceWidthMm },
            AxisY: rawAxisY with { SurfaceSpanMm = surfaceHeightMm },
            SurfaceWidthMm: surfaceWidthMm,
            SurfaceHeightMm: surfaceHeightMm,
            FingerCollections: fingerCollections);
    }

    private static int BuildLogicalRange(HidValueCapInfo cap) =>
        (int)Math.Clamp((long)cap.LogicalMax - cap.LogicalMin, 1L, int.MaxValue);

    internal static HidAxisInfo BuildAxisInfo(HidValueCapInfo cap, double fallbackSpanMm)
    {
        int logicalRange = BuildLogicalRange(cap);
        long physicalRange = (long)cap.PhysicalMax - cap.PhysicalMin;
        double mmPerUnit = GetMmPerPhysicalUnit(cap.Units, cap.UnitsExp);

        if (physicalRange > 0 && mmPerUnit > 0.0)
        {
            return new HidAxisInfo(
                cap.LinkCollection,
                cap.LogicalMin,
                cap.LogicalMax,
                logicalRange,
                physicalRange * mmPerUnit,
                HasPhysicalUnits: true);
        }

        return new HidAxisInfo(
            cap.LinkCollection,
            cap.LogicalMin,
            cap.LogicalMax,
            logicalRange,
            fallbackSpanMm,
            HasPhysicalUnits: false);
    }

    internal static double GetMmPerPhysicalUnit(uint units, uint unitsExp)
    {
        double baseMm = units switch
        {
            0x11 => 10.0, // SI Linear (cm)
            0x13 => 25.4, // English Linear (inch)
            _ => 0.0
        };

        if (baseMm <= 0.0)
        {
            return 0.0;
        }

        int nibble = (int)(unitsExp & 0x0F);
        int exp = nibble > 7 ? nibble - 16 : nibble;
        return baseMm * Math.Pow(10.0, exp);
    }
}

internal interface IHidReportReader : IDisposable
{
    bool TryGetUsageValue(ushort usagePage, ushort linkCollection, ushort usage, byte[] report, out uint value);
    bool TryGetUsages(ushort usagePage, ushort linkCollection, byte[] report, out ushort[] activeUsages);
}

internal sealed class NativeHidReportReader : IHidReportReader
{
    private IntPtr _preparsedDataPtr;
    private readonly GCHandle _pinnedHandle;
    private bool _disposed;

    public NativeHidReportReader(byte[] preparsedData)
    {
        ArgumentNullException.ThrowIfNull(preparsedData);
        _pinnedHandle = GCHandle.Alloc(preparsedData, GCHandleType.Pinned);
        _preparsedDataPtr = _pinnedHandle.AddrOfPinnedObject();
    }

    public IntPtr PreparsedDataPtr => _preparsedDataPtr;

    public bool TryGetUsageValue(ushort usagePage, ushort linkCollection, ushort usage, byte[] report, out uint value)
    {
        value = 0;
        if (_disposed)
        {
            return false;
        }

        int status = HidNative.HidP_GetUsageValue(
            HidNative.HidPInput,
            usagePage,
            linkCollection,
            usage,
            out value,
            _preparsedDataPtr,
            report,
            (uint)report.Length);

        return status == HidNative.HidPStatusSuccess;
    }

    public bool TryGetUsages(ushort usagePage, ushort linkCollection, byte[] report, out ushort[] activeUsages)
    {
        if (_disposed)
        {
            activeUsages = [];
            return false;
        }

        ushort[] buffer = new ushort[32];
        uint count = (uint)buffer.Length;
        int status = HidNative.HidP_GetUsages(
            HidNative.HidPInput,
            usagePage,
            linkCollection,
            buffer,
            ref count,
            _preparsedDataPtr,
            report,
            (uint)report.Length);

        if (status != HidNative.HidPStatusSuccess)
        {
            activeUsages = [];
            return false;
        }

        if (count == 0)
        {
            activeUsages = [];
            return true;
        }

        activeUsages = buffer.Take((int)Math.Min(count, (uint)buffer.Length)).ToArray();
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _preparsedDataPtr = IntPtr.Zero;
        if (_pinnedHandle.IsAllocated)
        {
            _pinnedHandle.Free();
        }
    }
}

public sealed class HidPtpParser : IDisposable
{
    private sealed class PendingFrame
    {
        public uint ScanTime { get; init; }
        public bool ButtonDown { get; init; }
        public List<TouchContact> Contacts { get; } = [];
    }

    private readonly HidPtpDescriptor _descriptor;
    private readonly IHidReportReader _reader;
    private readonly Func<long> _timestampProvider;

    private PendingFrame? _pendingFrame;
    private int _remainingContacts;
    private bool _disposed;

    internal HidPtpParser(
        HidPtpDescriptor descriptor,
        IHidReportReader reader,
        Func<long>? timestampProvider = null)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _timestampProvider = timestampProvider ?? (() => Environment.TickCount64);
    }

    internal HidPtpDescriptor Descriptor => _descriptor;

    public double SurfaceWidthMm => _descriptor.SurfaceWidthMm;
    public double SurfaceHeightMm => _descriptor.SurfaceHeightMm;

    public static HidPtpParser? TryCreate(byte[] preparsedData)
    {
        if (preparsedData is null || preparsedData.Length == 0)
        {
            return null;
        }

        var reader = new NativeHidReportReader(preparsedData);
        try
        {
            int status = HidNative.HidP_GetCaps(reader.PreparsedDataPtr, out HidNative.HIDP_CAPS caps);
            if (status != HidNative.HidPStatusSuccess ||
                caps.UsagePage != HidNative.UsagePageDigitizer ||
                caps.Usage != HidNative.UsageDigitizerTouchpad)
            {
                reader.Dispose();
                return null;
            }

            var valueCapInfos = new List<HidValueCapInfo>();
            if (caps.NumberInputValueCaps > 0)
            {
                ushort valLen = caps.NumberInputValueCaps;
                var rawValueCaps = new HidNative.HIDP_VALUE_CAPS[valLen];
                if (HidNative.HidP_GetValueCaps(HidNative.HidPInput, rawValueCaps, ref valLen, reader.PreparsedDataPtr) == HidNative.HidPStatusSuccess)
                {
                    for (int i = 0; i < valLen; i++)
                    {
                        HidNative.HIDP_VALUE_CAPS vc = rawValueCaps[i];
                        ushort uMin = vc.IsRange != 0 ? vc.UsageMin : vc.Usage;
                        ushort uMax = vc.IsRange != 0 ? vc.UsageMax : vc.Usage;
                        valueCapInfos.Add(new HidValueCapInfo(
                            vc.UsagePage,
                            vc.LinkCollection,
                            vc.ReportID,
                            uMin,
                            uMax,
                            vc.LogicalMin,
                            vc.LogicalMax,
                            vc.PhysicalMin,
                            vc.PhysicalMax,
                            vc.Units,
                            vc.UnitsExp));
                    }
                }
            }

            var buttonCapInfos = new List<HidButtonCapInfo>();
            if (caps.NumberInputButtonCaps > 0)
            {
                ushort btnLen = caps.NumberInputButtonCaps;
                var rawButtonCaps = new HidNative.HIDP_BUTTON_CAPS[btnLen];
                if (HidNative.HidP_GetButtonCaps(HidNative.HidPInput, rawButtonCaps, ref btnLen, reader.PreparsedDataPtr) == HidNative.HidPStatusSuccess)
                {
                    for (int i = 0; i < btnLen; i++)
                    {
                        HidNative.HIDP_BUTTON_CAPS bc = rawButtonCaps[i];
                        ushort uMin = bc.IsRange != 0 ? bc.UsageMin : bc.Usage;
                        ushort uMax = bc.IsRange != 0 ? bc.UsageMax : bc.Usage;
                        buttonCapInfos.Add(new HidButtonCapInfo(
                            bc.UsagePage,
                            bc.LinkCollection,
                            bc.ReportID,
                            uMin,
                            uMax));
                    }
                }
            }

            HidPtpDescriptor? descriptor = HidPtpDescriptor.TryCreate(
                caps.UsagePage,
                caps.Usage,
                caps.InputReportByteLength,
                valueCapInfos,
                buttonCapInfos);

            if (descriptor is null)
            {
                reader.Dispose();
                return null;
            }

            return new HidPtpParser(descriptor, reader);
        }
        catch
        {
            reader.Dispose();
            return null;
        }
    }

    public TouchFrame? ParseReport(byte[] report, long? timestampMs = null)
    {
        if (_disposed || report is null || report.Length == 0)
        {
            return null;
        }

        if (_descriptor.InputReportByteLength > 0 && report.Length < _descriptor.InputReportByteLength)
        {
            return null;
        }

        if (_descriptor.PtpReportId != 0 && report[0] != _descriptor.PtpReportId)
        {
            return null;
        }

        if (!_reader.TryGetUsageValue(
                HidNative.UsagePageDigitizer,
                _descriptor.ContactCountLinkCollection,
                HidNative.UsageDigitizerContactCount,
                report,
                out uint rawContactCount))
        {
            return null;
        }

        uint scanTime = 0;
        if (_descriptor.HasScanTimeCap)
        {
            if (!_reader.TryGetUsageValue(
                    HidNative.UsagePageDigitizer,
                    _descriptor.ScanTimeLinkCollection,
                    HidNative.UsageDigitizerScanTime,
                    report,
                    out scanTime))
            {
                return null;
            }
        }

        if (rawContactCount > 1024)
        {
            _pendingFrame = null;
            _remainingContacts = 0;
            return null;
        }

        int contactCount = (int)rawContactCount;

        // Staleness guard: discard incomplete dropped continuation packet if ScanTime moved on and contactCount == 0
        if (_pendingFrame is not null &&
            contactCount == 0 &&
            _remainingContacts > 0 &&
            scanTime != _pendingFrame.ScanTime)
        {
            _pendingFrame = null;
            _remainingContacts = 0;
        }

        if (contactCount > 0 || _pendingFrame is null)
        {
            bool buttonDown = false;
            if (_descriptor.HasButtonDownCap &&
                _reader.TryGetUsages(
                    HidNative.UsagePageButton,
                    _descriptor.ButtonDownLinkCollection,
                    report,
                    out ushort[] buttonUsages))
            {
                buttonDown = buttonUsages.Contains(HidNative.UsageButtonPrimary);
            }

            _pendingFrame = new PendingFrame
            {
                ScanTime = scanTime,
                ButtonDown = buttonDown
            };
            _remainingContacts = contactCount;
        }

        for (int i = 0; i < _descriptor.FingerCollections.Count && _remainingContacts > 0; i++)
        {
            HidFingerCollectionCaps slot = _descriptor.FingerCollections[i];
            if (!TryReadContact(slot, report, out TouchContact contact))
            {
                // Malformed/incomplete contact payload; discard pending frame cleanly.
                _pendingFrame = null;
                _remainingContacts = 0;
                return null;
            }

            _pendingFrame.Contacts.Add(contact);
            _remainingContacts--;
        }

        if (_remainingContacts <= 0)
        {
            PendingFrame completed = _pendingFrame;
            _pendingFrame = null;
            _remainingContacts = 0;

            return new TouchFrame(
                TimestampMs: timestampMs ?? _timestampProvider(),
                ScanTime: completed.ScanTime,
                SurfaceWidthMm: _descriptor.SurfaceWidthMm,
                SurfaceHeightMm: _descriptor.SurfaceHeightMm,
                ButtonDown: completed.ButtonDown,
                Contacts: completed.Contacts);
        }

        return null;
    }

    private bool TryReadContact(HidFingerCollectionCaps slot, byte[] report, out TouchContact contact)
    {
        contact = default;

        if (!_reader.TryGetUsageValue(
                HidNative.UsagePageGenericDesktop,
                slot.LinkCollection,
                HidNative.UsageGenericDesktopX,
                report,
                out uint rawX))
        {
            return false;
        }

        if (!_reader.TryGetUsageValue(
                HidNative.UsagePageGenericDesktop,
                slot.LinkCollection,
                HidNative.UsageGenericDesktopY,
                report,
                out uint rawY))
        {
            return false;
        }

        int contactId = 0;
        if (slot.HasContactIdCap)
        {
            if (!_reader.TryGetUsageValue(
                    HidNative.UsagePageDigitizer,
                    slot.LinkCollection,
                    HidNative.UsageDigitizerContactId,
                    report,
                    out uint rawId))
            {
                return false;
            }

            contactId = unchecked((int)rawId);
        }

        bool tip = false;
        bool confidence = !slot.HasConfidenceCap;
        if (slot.HasTipCap || slot.HasConfidenceCap)
        {
            if (!_reader.TryGetUsages(
                    HidNative.UsagePageDigitizer,
                    slot.LinkCollection,
                    report,
                    out ushort[] digitizerUsages))
            {
                return false;
            }

            if (slot.HasTipCap)
            {
                tip = digitizerUsages.Contains(HidNative.UsageDigitizerTipSwitch);
            }

            if (slot.HasConfidenceCap)
            {
                confidence = digitizerUsages.Contains(HidNative.UsageDigitizerConfidence);
            }
        }

        int pressure = -1;
        if (slot.HasPressureCap &&
            _reader.TryGetUsageValue(
                HidNative.UsagePageDigitizer,
                slot.LinkCollection,
                HidNative.UsageDigitizerTipPressure,
                report,
                out uint rawPressure))
        {
            pressure = unchecked((int)rawPressure);
        }

        int fingerType = -1;
        if (slot.HasFingerTypeCap &&
            _reader.TryGetUsageValue(
                HidNative.UsagePageVendorAmt,
                slot.LinkCollection,
                HidNative.UsageVendorFingerType,
                report,
                out uint rawFingerType))
        {
            fingerType = unchecked((int)rawFingerType);
        }

        double xNorm = Math.Clamp(
            ((double)rawX - _descriptor.AxisX.LogicalMin) / _descriptor.AxisX.LogicalRange,
            0.0,
            1.0);
        double yNorm = Math.Clamp(
            ((double)rawY - _descriptor.AxisY.LogicalMin) / _descriptor.AxisY.LogicalRange,
            0.0,
            1.0);

        double xMm = xNorm * _descriptor.SurfaceWidthMm;
        double yMm = yNorm * _descriptor.SurfaceHeightMm;

        contact = new TouchContact(
            Id: contactId,
            Tip: tip,
            Confidence: confidence,
            X: xNorm,
            Y: yNorm,
            XMm: xMm,
            YMm: yMm,
            Pressure: pressure,
            FingerType: fingerType);

        return true;
    }

    public void Reset()
    {
        _pendingFrame = null;
        _remainingContacts = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pendingFrame = null;
        _remainingContacts = 0;
        _reader.Dispose();
    }
}
