using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Engine
{
    // Represents an item on the queue.
    public class TimeQueueItem<T>
    {
        public DateTime Time { get; private set; }
        public T Item { get; private set; }

        public TimeQueueItem(DateTime time, T item)
        {
            Time = time;
            Item = item;
        }
    }

    // TimeQueueItem comparer. Uses DateTime.Compare.
    public class TimeQueueItemComparer<T> : IComparer<TimeQueueItem<T>>
    {
        public int Compare(TimeQueueItem<T>? x, TimeQueueItem<T>? y) =>
            DateTime.Compare(x!.Time, y!.Time);
    }

    public class TimeQueue<T> : IEnumerable<TimeQueueItem<T>>
    {
        private static TimeQueueItemComparer<T> comparer = new TimeQueueItemComparer<T>();
        private List<TimeQueueItem<T>> queue = new();

        public TimeQueue()
        {
            queue = new();
        }

        public TimeQueue(IEnumerable<TimeQueueItem<T>> collection)
        {
            // List.Sort is unstable, so equal times can swap. OrderBy is stable:
            // a save/load rebuild, and the InstanceProcessorsQueue copy, keep
            // the saved order for ties.
            queue = collection.OrderBy(item => item.Time).ToList();
        }

        public TimeQueue(IEnumerable<(DateTime, T)> collection)
        {
            queue = collection
                .Select(pair => new TimeQueueItem<T>(pair.Item1, pair.Item2))
                .OrderBy(item => item.Time)
                .ToList();
        }

        // Add and sort the queue.
        public void Add(DateTime time, T item)
        {
            var i = new TimeQueueItem<T>(time, item);

            if (queue.Count == 0)
            {
                queue.Add(i);
            }
            else
            {
                var idx = queue.BinarySearch(i, comparer);
                queue.Insert(idx < 0 ? ~idx : idx, i);
            }
        }

        // List RemoveAt. No need to sort. Exception if invalid idx.
        public void RemoveAt(int idx)
        {
            queue.RemoveAt(idx);
        }

        // Removes the matching items in place. What stays keeps its order.
        public int RemoveAll(Predicate<TimeQueueItem<T>> match) => queue.RemoveAll(match);

        // Splits off all items before the specified time from the queue.
        public TimeQueueItem<T>[] Split(DateTime time)
        {
            List<TimeQueueItem<T>> ret = new();

            for (int i = 0; i < queue.Count; i++)
            {
                if (queue[i].Time <= time)
                    ret.Add(queue[i]);
                else
                    break;
            }

            for (int i = 0; i < ret.Count; i++)
                RemoveAt(0);

            return ret.ToArray();
        }

        // Implement IEnumerator.
        public IEnumerator<TimeQueueItem<T>> GetEnumerator()
        {
            return queue.GetEnumerator();
        }

        // Implement IEnumerator.
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}
