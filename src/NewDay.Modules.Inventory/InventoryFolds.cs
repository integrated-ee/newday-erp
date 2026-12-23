using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>The pure folds of the inventory streams and synchronous rows. Replaying the log rebuilds identical state.</summary>
internal static class InventoryFolds
{
    /// <summary>The stock stream: buckets, quantity, provisional value, latest date and version.</summary>
    public static StockState? Stock(StockState? state, Event e)
    {
        if (e is StockReservationChanged r)
        {
            return Reserve(state ?? new StockState(r.ItemNo, r.LocationCode, [], 0m, 0m, DateOnly.MinValue, 0), r);
        }

        if (e is not StockMovementPosted m)
        {
            return state;
        }

        var buckets = (state?.Buckets ?? []).ToDictionary(b => (b.Bin, b.Lot), b => b.Quantity);
        foreach (var line in m.Lines)
        {
            var quantity = buckets.GetValueOrDefault((line.Bin, line.Lot)) + line.Quantity;
            if (quantity < 0)
            {
                // A bug guard: postings check availability; the fold never makes a bucket negative.
                throw new InvalidOperationException($"Movement {m.DocumentNo} would take {m.ItemNo} at {m.LocationCode} below zero in bin '{line.Bin}', lot '{line.Lot}'.");
            }

            buckets[(line.Bin, line.Lot)] = quantity;
        }

        var kept = buckets
            .Where(b => b.Value != 0)
            .OrderBy(b => b.Key.Bin ?? "", StringComparer.Ordinal)
            .ThenBy(b => b.Key.Lot ?? "", StringComparer.Ordinal)
            .Select(b => new StockBucket(b.Key.Bin, b.Key.Lot, b.Value))
            .ToArray();
        var last = state is null || m.PostingDate > state.LastDate ? m.PostingDate : state.LastDate;
        return new StockState(
            m.ItemNo,
            m.LocationCode,
            kept,
            Zero((state?.Quantity ?? 0m) + m.Lines.Sum(l => l.Quantity)),
            Zero((state?.Value ?? 0m) + m.Lines.Sum(l => l.Value)),
            last,
            m.Version)
        {
            Reserved = state?.Reserved ?? 0m,
            ReservedByLot = state?.ReservedByLot ?? [],
            ReservationSequence = state?.ReservationSequence ?? 0,
            Reservations = state?.Reservations ?? [],
            Units = m.Specific ? Units(state?.Units, m) : state?.Units,
        };
    }

    /// <summary>
    /// A stock stream after a reservation change (I-M8): the component line's entry replaced (left out at zero), the totals
    /// summed again, the creation sequence moved on. The movement count (<see cref="StockState.Version"/>) is unchanged.
    /// </summary>
    public static StockState Reserve(StockState state, StockReservationChanged r)
    {
        var lots = r.Lots.Where(l => l.Quantity != 0m).ToArray();
        var entries = state.Reservations.Where(x => x.OrderNo != r.OrderNo || x.ComponentLineNo != r.ComponentLineNo)
            .Concat(lots.Length == 0 ? [] : [new StockReservationEntry(r.OrderNo, r.ComponentLineNo, lots, r.CreationSequence)])
            .OrderBy(x => x.CreationSequence)
            .ToArray();
        var byLot = entries.SelectMany(x => x.Lots)
            .GroupBy(l => l.Lot)
            .Select(g => new LotReservation(g.Key, g.Sum(l => l.Quantity)))
            .Where(l => l.Quantity != 0m)
            .OrderBy(l => l.Lot ?? "", StringComparer.Ordinal)
            .ToArray();
        return state with
        {
            Reservations = entries,
            Reserved = byLot.Sum(l => l.Quantity),
            ReservedByLot = byLot,
            ReservationSequence = Math.Max(state.ReservationSequence, r.CreationSequence),
        };
    }

    /// <summary>An item's method change stream: a change to FIFO is kept until its reversal (back to average) clears it.</summary>
    public static MethodChangeState? MethodChange(MethodChangeState? state, Event e) => e is CostingMethodChanged c
        ? new MethodChangeState(c.ItemNo, c.To == CostingMethod.Fifo ? new MethodChangeRecord(c.DocumentNo ?? "", c.PostingDate, c.OpeningValue, c.RestatementAccount, c.Streams) : null)
        : state;

    /// <summary>The reservation row of a reservation change: <c>reservation/{company}:{item}:{location}:{order}:{line}</c>.</summary>
    public static string ReservationKey(StreamId stream, StockReservationChanged r) =>
        $"{InventoryStreams.CompanyOf(stream)}:{r.ItemNo}:{r.LocationCode}:{r.OrderNo}:{r.ComponentLineNo}";

    /// <summary>The reservation row after a change: its lots and total; the creation sequence it was made with.</summary>
    public static ReservationState Reservation(ReservationState? row, StockReservationChanged r)
    {
        var lots = r.Lots.Where(l => l.Quantity != 0m).ToArray();
        return new ReservationState(r.ItemNo, r.LocationCode, r.OrderNo, r.ComponentLineNo, lots.Sum(l => l.Quantity), lots, row?.CreationSequence ?? r.CreationSequence);
    }

    /// <summary>
    /// A specific item's units after a movement: an inbound line adds its value to its lot, or splits it over its serials
    /// by the cumulative rule; an outbound line takes its value from its lot, or removes its serials. Bin moves change no
    /// value. Sorted by key; null when none is left.
    /// </summary>
    private static IReadOnlyList<SpecificUnitValue>? Units(IReadOnlyList<SpecificUnitValue>? units, StockMovementPosted m)
    {
        if (m.Kind is StockMovementKind.BinMoveOut or StockMovementKind.BinMoveIn)
        {
            return units;
        }

        var map = (units ?? []).ToDictionary(u => u.Key, u => (u.Quantity, u.Value), StringComparer.Ordinal);
        foreach (var line in m.Lines)
        {
            if (line.Quantity == 0m)
            {
                continue;
            }

            if (line.Serials is { Count: > 0 } serials)
            {
                var decimals = (decimal.GetBits(line.Value)[3] >> 16) & 0xFF;
                for (var k = 0; k < serials.Count; k++)
                {
                    if (line.Quantity < 0m)
                    {
                        map.Remove(serials[k]);
                        continue;
                    }

                    var share = decimal.Round(line.Value * (k + 1) / serials.Count, decimals, MidpointRounding.AwayFromZero)
                        - decimal.Round(line.Value * k / serials.Count, decimals, MidpointRounding.AwayFromZero);
                    var held = map.GetValueOrDefault(serials[k]);
                    map[serials[k]] = (held.Quantity + 1m, held.Value + share);
                }
            }
            else if (line.Lot is { } lot)
            {
                var held = map.GetValueOrDefault(lot);
                var next = (Quantity: held.Quantity + line.Quantity, Value: held.Value + line.Value);
                if (next.Quantity <= 0m)
                {
                    map.Remove(lot);
                }
                else
                {
                    map[lot] = next;
                }
            }
        }

        return map.Count == 0 ? null : [.. map.OrderBy(u => u.Key, StringComparer.Ordinal).Select(u => new SpecificUnitValue(u.Key, u.Value.Quantity, u.Value.Value))];
    }

    /// <summary>Zero as plain 0 (no trailing decimals), so a stream that comes back to nothing reads as one that never moved.</summary>
    private static decimal Zero(decimal value) => value == 0m ? 0m : value;

    /// <summary>The document stream: what was posted, and when it was reversed.</summary>
    public static StockDocumentState? Document(StockDocumentState? state, Event e) => e switch
    {
        StockReceiptPosted r => new StockDocumentState(
            r.No,
            StockDocumentKind.Receipt,
            r.PostingDate,
            r.LocationCode,
            r.Opening,
            [.. r.Lines.Select(l => new StockDocumentLine(
                l.ItemNo, l.Quantity, l.UnitCost, l.Value, l.Bin, l.Lot, l.Serials, l.OffsetAccount, l.OffsetDimensions, l.Version, l.Line, MovedValue: l.MovedValue))],
            null),
        StockIssuePosted i => new StockDocumentState(
            i.No,
            StockDocumentKind.Issue,
            i.PostingDate,
            i.LocationCode,
            false,
            [.. i.Lines.Select(l => new StockDocumentLine(l.ItemNo, l.Quantity, null, l.Value, l.Bin, l.Lot, l.Serials, l.OffsetAccount, l.OffsetDimensions, l.Version, l.Line))],
            null),
        StockTransferPosted t => new StockDocumentState(
            t.No,
            StockDocumentKind.Transfer,
            t.PostingDate,
            t.FromLocationCode,
            false,
            [.. t.Lines.Select(l => new StockDocumentLine(l.ItemNo, l.Quantity, null, l.Value, l.FromBin, l.Lot, l.Serials, "", Dimensions.None, l.OutVersion, l.OutLine, l.ToBin, l.InVersion, l.InLine))],
            null,
            ToLocationCode: t.ToLocationCode),
        StockBinsMoved b => new StockDocumentState(
            b.No,
            StockDocumentKind.BinMove,
            b.PostingDate,
            b.LocationCode,
            false,
            [.. b.Lines.Select(l => new StockDocumentLine(l.ItemNo, l.Quantity, null, 0m, l.FromBin, l.Lot, l.Serials, "", Dimensions.None, l.Version, l.OutLine, l.ToBin, l.Version, l.InLine))],
            null),
        StockCountPosted c => new StockDocumentState(
            c.No,
            StockDocumentKind.Count,
            c.PostingDate,
            c.LocationCode,
            false,
            [.. c.Lines.Select(l => new StockDocumentLine(
                l.ItemNo, l.Difference, l.UnitCost, l.Value, l.Bin, l.Lot, l.Serial is { } serial ? [serial] : null, l.OffsetAccount, l.OffsetDimensions, l.Version ?? 0, l.Line ?? 0,
                BookQuantity: l.BookQuantity, CountedQuantity: l.CountedQuantity))],
            null,
            CountDate: c.CountDate,
            CountedBy: c.CountedBy,
            ApprovedBy: c.ApprovedBy,
            Reason: c.Reason),
        StockDocumentReversed v when state is not null => state with { ReversedOn = v.PostingDate },
        _ => state,
    };

    /// <summary>The movement row's key: the stock stream's key and the version.</summary>
    public static string MovementKey(StreamId stream, StockMovementPosted e) =>
        stream.Key + ":" + e.Version.ToString(CultureInfo.InvariantCulture);

    /// <summary>The movement row, written once.</summary>
    public static StockMovementRow? Movement(StockMovementRow? row, StockMovementPosted e) =>
        row ?? new StockMovementRow(e.ItemNo, e.LocationCode, e.Version, e.PostingDate, e.DocumentNo, e.Kind, e.Lines) { Rule = e.Rule };

    /// <summary>The directory row's key: the company, for a stream's first movement only.</summary>
    public static string? DirectoryKey(StreamId stream, StockMovementPosted e) => e.FirstOfStream ? InventoryStreams.CompanyOf(stream) : null;

    /// <summary>Adds the stream to the directory.</summary>
    public static StockDirectoryRow? Directory(StockDirectoryRow? row, StockMovementPosted e)
    {
        var entries = row?.Entries ?? [];
        return entries.Any(x => x.ItemNo == e.ItemNo && x.LocationCode == e.LocationCode)
            ? row
            : new StockDirectoryRow([.. entries, new StockDirectoryEntry(e.ItemNo, e.LocationCode)]);
    }

    /// <summary>The item-moved row's key, for the item's first movement only.</summary>
    public static string? ItemMovedKey(StreamId stream, StockMovementPosted e) =>
        e.FirstOfItem ? InventoryStreams.CompanyOf(stream) + ":" + e.ItemNo : null;

    /// <summary>The item-moved row, written once.</summary>
    public static ItemMovedRow? ItemMoved(ItemMovedRow? row, StockMovementPosted e) => row ?? new ItemMovedRow(e.ItemNo, e.LocationCode, e.DocumentNo);

    /// <summary>The serial rows a movement changes.</summary>
    public static IReadOnlyList<string> SerialKeys(StreamId stream, StockMovementPosted e)
    {
        var company = InventoryStreams.CompanyOf(stream);
        return [.. e.Lines.SelectMany(l => l.Serials ?? []).Distinct(StringComparer.Ordinal).Select(s => company + ":" + e.ItemNo + ":" + InventoryStreams.Escape(s))];
    }

    /// <summary>Where a serial is after the movement.</summary>
    public static StockSerialState? Serial(string key, StockSerialState? row, StockMovementPosted e)
    {
        var serial = InventoryStreams.Unescape(key[(key.LastIndexOf(':') + 1)..])!;
        foreach (var line in e.Lines.Where(l => l.Serials?.Contains(serial, StringComparer.Ordinal) == true))
        {
            row = line.Quantity > 0
                ? new StockSerialState(e.ItemNo, serial, true, e.LocationCode, line.Bin, line.Lot)
                : new StockSerialState(e.ItemNo, serial, false, null, null, null);
        }

        return row;
    }

    /// <summary>The lot rows a movement or an attribute correction changes.</summary>
    public static IReadOnlyList<string> LotKeys(StreamId stream, Event e)
    {
        var company = InventoryStreams.CompanyOf(stream);
        return e switch
        {
            StockMovementPosted m => [.. m.Lines.Select(l => l.Lot).OfType<string>().Distinct(StringComparer.Ordinal).Select(l => company + ":" + m.ItemNo + ":" + InventoryStreams.Escape(l))],
            LotAttributesCorrected c => [company + ":" + c.ItemNo + ":" + InventoryStreams.Escape(c.Lot)],
            _ => [],
        };
    }

    /// <summary>The lot row's fold: a movement of the lot, or a correction of its attributes (a new version, no value).</summary>
    public static StockLotState? LotRow(string key, StockLotState? row, Event e)
    {
        var lot = InventoryStreams.Unescape(key[(key.LastIndexOf(':') + 1)..])!;
        return e switch
        {
            StockMovementPosted m => Lot(lot, row, m),
            LotAttributesCorrected c when row is not null => Corrected(row, c.Attributes),
            _ => row,
        };
    }

    /// <summary>
    /// A lot row after a movement (manufacturing I-M7): its expiry and attributes from the line that created it, its
    /// quantity on hand over every location, and its remaining length: the quantity for an item whose quantity is a
    /// length, else its length. Null when the movement does not name the lot and the lot does not exist.
    /// </summary>
    public static StockLotState? Lot(string lot, StockLotState? row, StockMovementPosted m)
    {
        var lines = m.Lines.Where(l => l.Lot == lot).ToArray();
        if (row is null && lines.Length == 0)
        {
            return null;
        }

        var expiry = row?.Expiry ?? lines.Select(l => l.LotExpiry).FirstOrDefault(x => x is not null);
        var attributes = row?.Attributes ?? lines.Select(l => l.LotAttributes).FirstOrDefault(x => x is not null);
        var quantity = (row?.Quantity ?? 0m) + lines.Sum(l => l.Quantity);
        var lengthIsQuantity = m.LengthIsQuantity || row?.LengthIsQuantity == true;
        var remainingLength = lengthIsQuantity ? quantity : row?.RemainingLength ?? attributes?.Length;
        var here = (row?.Locations.FirstOrDefault(x => x.LocationCode == m.LocationCode)?.Quantity ?? 0m) + lines.Sum(l => l.Quantity);
        var locations = (row?.Locations ?? []).Where(x => x.LocationCode != m.LocationCode)
            .Concat(here == 0m ? [] : [new LotLocationQuantity(m.LocationCode, here)])
            .OrderBy(x => x.LocationCode, StringComparer.Ordinal)
            .ToArray();
        return new StockLotState(m.ItemNo, lot, expiry, quantity) { Attributes = attributes, RemainingLength = remainingLength, LengthIsQuantity = lengthIsQuantity, Locations = locations };
    }

    /// <summary>A lot record after an attribute correction: the new attributes; a corrected length moves the remaining length unless it is the quantity.</summary>
    public static StockLotState Corrected(StockLotState row, LotAttributes attributes)
    {
        var remaining = row.LengthIsQuantity || attributes.Length is not { } newLength
            ? row.RemainingLength
            : (row.RemainingLength ?? newLength) + newLength - (row.Attributes?.Length ?? newLength);
        return row with { Attributes = attributes, RemainingLength = remaining };
    }

    /// <summary>The on-hand rows a movement changes: one per bucket, and one per serial of a serial line; a value-only line (quantity 0) changes none.</summary>
    public static IReadOnlyList<string> OnHandKeys(StreamId stream, StockMovementPosted e)
    {
        var company = InventoryStreams.CompanyOf(stream);
        return [.. e.Lines.Where(l => l.Quantity != 0).SelectMany(l => l.Serials is { Count: > 0 } serials
                ? serials.Select(s => InventoryStreams.OnHandKey(company, e.ItemNo, e.LocationCode, l.Bin, l.Lot, s))
                : [InventoryStreams.OnHandKey(company, e.ItemNo, e.LocationCode, l.Bin, l.Lot, null)])
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The quantity of one bucket or serial after the movement.</summary>
    public static StockOnHandState? OnHand(string key, StockOnHandState? row, StockMovementPosted e)
    {
        var parts = key.Split(':');
        var bin = InventoryStreams.Unescape(parts[^3]);
        var lot = InventoryStreams.Unescape(parts[^2]);
        var serial = InventoryStreams.Unescape(parts[^1]);
        var lines = e.Lines.Where(l => l.Bin == bin && l.Lot == lot).ToArray();
        var change = serial is null
            ? lines.Where(l => l.Serials is not { Count: > 0 }).Sum(l => l.Quantity)
            : lines.Where(l => l.Serials?.Contains(serial, StringComparer.Ordinal) == true).Sum(l => Math.Sign(l.Quantity));
        var expiry = row?.LotExpiry ?? lines.Select(l => l.LotExpiry).FirstOrDefault(x => x is not null);
        return new StockOnHandState(e.ItemNo, e.LocationCode, bin, lot, expiry, serial, (row?.Quantity ?? 0m) + change);
    }
}
