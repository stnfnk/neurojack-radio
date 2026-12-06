using System.Text.Json;
using System.Text.Json.Nodes;

namespace NeuroJack.Radio;

static class FrameJson
{
    public static string Compact(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    public static JsonObject Public(Reading frame)
    {
        var body = new JsonObject
        {
            ["state"] = frame.State,
            ["board_id"] = frame.BoardId == null ? Null() : JsonValue.Create(frame.BoardId.Value),
            ["board_name"] = frame.BoardName,
            ["focus"] = Nullable(frame.Focus),
            ["relax"] = Nullable(frame.Relax),
            ["movement"] = Nullable(frame.Movement),
            ["heart_rate"] = Nullable(frame.HeartRate),
            ["hr_rise"] = Nullable(frame.HrRise),
            ["hr_base"] = Nullable(frame.HrBase),
            ["contact"] = frame.Contact,
            ["channels"] = Channels(frame.Channels),
            ["settling"] = frame.Settling,
            ["trusted"] = frame.Trusted,
            ["reason"] = frame.Reason,
        };
        if (frame.Paused != null)
            body["paused"] = frame.Paused.Value;
        if (frame.Bands != null)
        {
            var bands = new JsonArray();
            foreach (var band in frame.Bands)
            {
                bands.Add(new JsonObject
                {
                    ["name"] = band.Name,
                    ["hz"] = band.Hz,
                    ["power"] = band.Power,
                });
            }
            body["bands"] = bands;
        }
        if (frame.Oxygen != null)
            body["oxygen"] = frame.Oxygen.Value;
        if (frame.Battery != null)
            body["battery"] = frame.Battery.Value;
        return body;
    }

    static JsonNode Nullable(double? value) => value == null ? Null() : JsonValue.Create(value.Value);

    static JsonNode Null() => JsonNode.Parse("null")!;

    static JsonArray Channels(List<ChannelReading> channels)
    {
        var array = new JsonArray();
        foreach (var channel in channels)
        {
            var item = new JsonObject
            {
                ["name"] = channel.Name,
                ["kind"] = channel.Kind,
                ["live"] = channel.Live,
            };
            if (channel.Value != null)
                item["value"] = channel.Value.Value;
            if (channel.Std != null)
                item["std"] = channel.Std.Value;
            array.Add(item);
        }
        return array;
    }
}
