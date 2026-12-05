using System;
using System.Collections.Generic;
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
        lock (SubscribeLock)
        {
            if (subscribers.TryGetValue(messageType, out var subs))
                subs.RemoveAll(sub => sub.Handler == handler);
        }
    }

    // Under the same lock as Subscribe, so a Clear racing a Subscribe cannot drop the half-made entry and orphan the handler.
    internal void Clear()
    {
        lock (SubscribeLock) subscribers.Clear();
    }

    /// <summary>
    /// Calls every subscriber's handler for the message, over a snapshot of the list taken now (a handler that subscribes or
    /// unsubscribes does not change this delivery). Each handler and filter runs in its own try/catch, so one that throws,
    /// synchronously or not, never stops the later ones. Their faults are still reported: the returned task faults with
    /// all of them once every handler has run (the engine's PublishObserved surfaces that).
    /// </summary>
    public Task Publish(Message message)
    {
        if (!subscribers.TryGetValue(message.MessageType, out var handlers)) return Task.CompletedTask;
        var snapshot = handlers.ToArray();
        List<Task>? tasks = null;
        foreach (var (handler, filter) in snapshot)
        {
            Task task;
            try
            {
                if (!(filter?.Invoke(message) ?? true)) continue;
                task = handler(message) ?? Task.CompletedTask;
            }
            catch (Exception e)
            {
                task = Task.FromException(e);
            }
            if (task.IsCompletedSuccessfully) continue;
            (tasks ??= new List<Task>()).Add(task);
        }
        return tasks == null ? Task.CompletedTask : Task.WhenAll(tasks);
    }
}
