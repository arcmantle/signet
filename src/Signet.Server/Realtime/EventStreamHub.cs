using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace Signet.Server.Realtime;

public sealed record SignetEvent(string Type, object Payload, DateTimeOffset Timestamp);

public sealed class EventStreamHub
{
    private readonly ConcurrentDictionary<Guid, Channel<string>> _subscribers = new();

    public (Guid Id, ChannelReader<string> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _subscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (_subscribers.TryRemove(id, out var ch))
        {
            ch.Writer.TryComplete();
        }
    }

    public void Publish(string type, object payload)
    {
        var json = JsonSerializer.Serialize(new SignetEvent(type, payload, DateTimeOffset.UtcNow), new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        foreach (var (_, channel) in _subscribers)
        {
            channel.Writer.TryWrite(json);
        }
    }
}
