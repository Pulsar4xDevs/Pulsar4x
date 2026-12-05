using System;
using System.Linq;
using System.Threading.Tasks;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Messaging;

public class MessagePublisher
{
    private static readonly MessagePublisher instance = new MessagePublisher();
    private MessagePublisher() {}
    public static MessagePublisher Instance => instance;
    public delegate Task MessageHandler(Message message);
    private static SafeDictionary<MessageTypes, SafeList<(MessageHandler Handler, Func<Message, bool>? Filter)>> subscribers = new ();

    // Check-then-add on the dictionary must be one step: two clients subscribing at once for a type nobody had subscribed to yet
    // (the first connections after a game starts) both saw no entry, and the second Add threw a duplicate-key exception.
    private static readonly object SubscribeLock = new();

    public void Subscribe(MessageTypes messageType, MessageHandler handler, Func<Message, bool>? filter = null)
    {
        lock (SubscribeLock)
        {
            if (subscribers.TryGetValue(messageType, out var subs))
            {
                subs.Add((handler, filter));
                return;
            }

            subscribers.Add(messageType, [(handler, filter)]);
        }
    }

    public void Unsubscribe(MessageTypes messageType, MessageHandler handler)
    {
        if(subscribers.TryGetValue(messageType, out var subs))
        {
            subs.RemoveAll(sub => sub.Handler == handler);
        }
    }

    internal void Clear()
    {
        subscribers.Clear();
    }

    public async Task Publish(Message message)
    {
        if (subscribers.TryGetValue(message.MessageType, out var handlers))
        {
            var tasks = handlers
                .Where(h => h.Filter?.Invoke(message) ?? true)
                .Select(h => h.Handler(message));

            await Task.WhenAll(tasks);
        }
    }
}