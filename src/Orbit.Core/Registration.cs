using System.Text.Json;

namespace Orbit.Core;

internal sealed record Registration(string Serial, string Name, int DisplayIndex, int Slot, string? Firmware)
{
    internal static Registration[] Load(string path, out bool singleDongle, out string? dongleSerial, out int? slotMask)
    {
        slotMask = 0;
        singleDongle = false;
        dongleSerial = null;
        using var file = ViveMonitor.OpenShared(path);
        if (file.Length > 256 * 1024) throw new InvalidDataException();
        using var document = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 10 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (!root.TryGetProperty("Dongles", out var dongles) || dongles.ValueKind == JsonValueKind.Null)
        {
            if (Number(root, "dongle_count") == 0) return [];
            throw new InvalidDataException();
        }
        if (dongles.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
        singleDongle = dongles.GetArrayLength() == 1 && Number(root, "dongle_count") is -1 or 1;
        if (!singleDongle && (dongles.GetArrayLength() != 0 || Number(root, "dongle_count") > 0))
            slotMask = null;
        bool unambiguous = singleDongle;

        var distinct = new Dictionary<string, Registration>(StringComparer.OrdinalIgnoreCase);
        foreach (var dongle in dongles.EnumerateArray())
        {
            if (dongle.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            if (singleDongle) dongleSerial = Text(dongle, "serial");
            if (!dongle.TryGetProperty("Trackers", out var trackers) || trackers.ValueKind != JsonValueKind.Array)
            {
                if (Number(dongle, "tracker_count") == 0) continue;
                throw new InvalidDataException();
            }
            int expected = Number(dongle, "tracker_count");
            if (expected >= 0 && expected != trackers.GetArrayLength()) slotMask = null;
            foreach (var item in trackers.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || distinct.Count >= 64)
                    throw new InvalidDataException();
                var serial = Text(item, "strTrackerSN");
                var slot = Number(item, "uTrackerIndex");
                if (serial is null || slot < 0)
                {
                    slotMask = null;
                    unambiguous = false;
                    continue;
                }
                if (slot > 4 || (slotMask & (1 << slot)) != 0) slotMask = null;
                else slotMask |= 1 << slot;
                int order = Number(item, "uDisplayIndex");
                if (order < 0) order = slot;
                var name = Text(item, "strTrackerName") ?? $"VIVE Ultimate Tracker {order + 1}";
                if (!distinct.TryAdd(serial, new Registration(serial, name, order, slot, Text(item, "strTrackerFWVersion"))))
                    unambiguous = false;
            }
        }
        if (!unambiguous) dongleSerial = null;
        if (!unambiguous && singleDongle) slotMask = null;
        return distinct.Values.OrderBy(t => t.DisplayIndex).ThenBy(t => t.Serial, StringComparer.Ordinal).ToArray();
    }

    private static string? Text(JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String) return null;
        string? value = field.GetString()?.Trim();
        return value is { Length: > 0 and <= 128 } && !value.Any(char.IsControl) ? value : null;
    }

    private static int Number(JsonElement item, string key) =>
        item.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
        field.TryGetInt32(out var value) && value is >= 0 and <= 255 ? value : -1;
}
