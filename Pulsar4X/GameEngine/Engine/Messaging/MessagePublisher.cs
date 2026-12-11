using System;
using System.Linq;
using System.Threading.Tasks;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Messaging;

/// <summary>One game's message bus (<see cref="Pulsar4X.Engine.Game.Messages"/>). Each game has its own.</summary>
public class MessagePublisher
{
    internal MessagePublisher() {}
    public delegate Task MessageHandler(Message message);
    private readonly SafeDictionary<MessageTypes, SafeList<(MessageHandler Handler, Func<Message, bool>? Filter)>> subscribers = new ();

    public void Subscribe(MessageTypes messageType, MessageHandler handler, Func<Message, bool>? filter = null)
    {
        if(subscribers.TryGetValue(messageType, out var subs))
        {
            subs.Add((handler, filter));
            return;
        }

        subscribers.Add(messageType, [(handler, filter)]);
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
