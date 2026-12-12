using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Marker for everything published on the <see cref="EventBus"/>.</summary>
    public interface ICrewEvent
    {
    }

    /// <summary>
    /// Typed, synchronous events: Publish calls every subscriber of that event type, on the caller's thread (the
    /// game's main thread), after the state change it describes has completed. A failing subscriber does not stop
    /// the others; its exception goes to <see cref="HandlerFailed"/>.
    /// </summary>
    public sealed class EventBus
    {
        private readonly Dictionary<Type, Delegate[]> _handlers = new Dictionary<Type, Delegate[]>();

        /// <summary>Every event, after its subscribers ran (the trace listens here).</summary>
        public event Action<ICrewEvent> Published;

        /// <summary>A subscriber threw. Arguments: the exception and the event being delivered.</summary>
        public event Action<Exception, ICrewEvent> HandlerFailed;

        public IDisposable Subscribe<T>(Action<T> handler) where T : ICrewEvent
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            // Copy on write: publishing never allocates and may safely run while handlers (un)subscribe.
            _handlers.TryGetValue(typeof(T), out Delegate[] current);
            var next = new Delegate[(current?.Length ?? 0) + 1];
            current?.CopyTo(next, 0);
            next[next.Length - 1] = handler;
            _handlers[typeof(T)] = next;
            return new Subscription(() => Unsubscribe(typeof(T), handler));
        }

        private void Unsubscribe(Type type, Delegate handler)
        {
            if (!_handlers.TryGetValue(type, out Delegate[] current))
                return;
            int index = Array.IndexOf(current, handler);
            if (index < 0)
                return;
            var next = new Delegate[current.Length - 1];
            Array.Copy(current, 0, next, 0, index);
            Array.Copy(current, index + 1, next, index, current.Length - index - 1);
            _handlers[type] = next;
        }

        public void Publish<T>(T e) where T : ICrewEvent
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            if (_handlers.TryGetValue(typeof(T), out Delegate[] handlers))
            {
                for (int i = 0; i < handlers.Length; i++)
                {
                    try
                    {
                        ((Action<T>)handlers[i])(e);
                    }
                    catch (Exception ex)
                    {
                        HandlerFailed?.Invoke(ex, e);
                    }
                }
            }
            Published?.Invoke(e);
        }

        public int SubscriberCount<T>() where T : ICrewEvent =>
            _handlers.TryGetValue(typeof(T), out Delegate[] handlers) ? handlers.Length : 0;

        private sealed class Subscription : IDisposable
        {
            private Action _dispose;
            public Subscription(Action dispose) { _dispose = dispose; }
            public void Dispose()
            {
                _dispose?.Invoke();
                _dispose = null;
            }
        }
    }
}
