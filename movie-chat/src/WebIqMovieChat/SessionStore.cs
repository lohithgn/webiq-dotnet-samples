using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;

namespace WebIqMovieChat;

public sealed class SessionStore(ServerSettings settings, TimeProvider time) : IDisposable
{
    private const int Capacity = 1024;
    private readonly object gate = new();
    private readonly TimeSpan ttl = TimeSpan.FromMinutes(settings.SessionTtlMinutes);
#pragma warning disable CS0618 // MemoryCacheOptions.Clock is the cache clock seam.
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = Capacity, Clock = new CacheClock(time) });
#pragma warning restore CS0618

    public Session GetOrCreate(Guid id)
    {
        lock (gate)
        {
            if (cache.TryGetValue(id, out Session? previous) && previous is not null)
                return previous;
            if (cache.Count >= Capacity)
                cache.Compact(0.1);
            var session = new Session(Guid.NewGuid());
            cache.Set(session.Id, session, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = ttl });
            return session;
        }
    }

    public (IReadOnlyList<ConversationMessage> History, Preferences Preferences) Snapshot(Session session)
    {
        lock (gate)
            return (session.History, session.Preferences);
    }

    public void Update(Session session, IEnumerable<ConversationMessage> history, Preferences preferences)
    {
        lock (gate)
        {
            if (!cache.TryGetValue(session.Id, out Session? current) || !ReferenceEquals(current, session))
                return;
            session.History = history.TakeLast(settings.MaxHistoryMessages).ToArray();
            session.Preferences = preferences;
        }
    }

    public void Delete(Guid id)
    {
        lock (gate)
            cache.Remove(id);
    }

    public void Dispose() => cache.Dispose();

    private sealed class CacheClock(TimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    public sealed class Session(Guid id)
    {
        public Guid Id { get; } = id;
        internal IReadOnlyList<ConversationMessage> History { get; set; } = [];
        internal Preferences Preferences { get; set; } = new();
    }
}
