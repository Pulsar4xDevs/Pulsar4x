using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Performance Display: hardware cache references and misses for this process, from Linux perf_event_open (the last-level
    /// cache counters, user space only, so it works at the default perf_event_paranoid of 2). One counter pair per thread; threads
    /// that start later are picked up on the next <see cref="Sample"/>. Anywhere it cannot run (not Linux, an unknown CPU
    /// architecture, no hardware counters in a VM, or a stricter paranoid setting) it reports why in <see cref="Unavailable"/>
    /// and counts nothing.
    /// </summary>
    public sealed class CacheMissCounter : IDisposable
    {
        const uint PerfTypeHardware = 0;
        const ulong PerfCountHwCacheReferences = 2;
        const ulong PerfCountHwCacheMisses = 3;
        // perf_event_attr flag bits: exclude_kernel (bit 5), exclude_hv (bit 6).
        const ulong ExcludeKernelAndHv = (1UL << 5) | (1UL << 6);
        // PERF_ATTR_SIZE_VER0: the oldest layout, accepted by every kernel that has perf_event_open.
        const int AttrSize = 64;

        readonly Dictionary<int, (int Refs, int Misses)> _threads = new();
        readonly long _syscall;
        // Counts kept from threads that have gone, so the totals never step back when their files are closed.
        ulong _goneRefs, _goneMisses;

        /// <summary>Why counting is off, or null when counters are open.</summary>
        public string? Unavailable { get; private set; }

        /// <summary>Totals since the counters opened.</summary>
        public ulong References { get; private set; }
        public ulong Misses { get; private set; }

        public CacheMissCounter()
        {
            _syscall = PerfEventOpenSyscall();
            if (!OperatingSystem.IsLinux())
                Unavailable = "Linux only (perf_event)";
            else if (_syscall < 0)
                Unavailable = "no perf_event_open for " + RuntimeInformation.ProcessArchitecture;
            else
                Sample();
        }

        /// <summary>The perf_event_open syscall number for this CPU (64-bit only, see <see cref="syscall"/>), or -1.</summary>
        static long PerfEventOpenSyscall() => RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 298,
            Architecture.Arm64 => 241,
            _ => -1,
        };

        /// <summary>Open counters for any new threads and read the totals. Does nothing when <see cref="Unavailable"/>.</summary>
        public void Sample()
        {
            if (Unavailable != null)
                return;
            var live = new HashSet<int>();
            try
            {
                foreach (var dir in Directory.EnumerateDirectories("/proc/self/task"))
                {
                    if (int.TryParse(Path.GetFileName(dir), out int tid))
                        live.Add(tid);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Stop("cannot list threads: " + e.Message);
                return;
            }

            foreach (int tid in live)
            {
                if (_threads.ContainsKey(tid))
                    continue;
                int refs = Open(tid, PerfCountHwCacheReferences, out int errno);
                if (refs < 0)
                {
                    // A thread can end between the listing and the open (ESRCH); skip it, any other refusal turns counting off.
                    if (errno == 3)
                        continue;
                    Stop(OpenFailure(errno));
                    return;
                }
                int misses = Open(tid, PerfCountHwCacheMisses, out errno);
                if (misses < 0)
                {
                    close(refs);
                    if (errno == 3)
                        continue;
                    Stop(OpenFailure(errno));
                    return;
                }
                _threads[tid] = (refs, misses);
            }

            ulong totalRefs = _goneRefs, totalMisses = _goneMisses;
            var gone = new List<int>();
            foreach (var (tid, fds) in _threads)
            {
                ulong r = Read(fds.Refs), m = Read(fds.Misses);
                totalRefs += r;
                totalMisses += m;
                if (!live.Contains(tid))
                {
                    _goneRefs += r;
                    _goneMisses += m;
                    gone.Add(tid);
                }
            }
            foreach (int tid in gone)
            {
                close(_threads[tid].Refs);
                close(_threads[tid].Misses);
                _threads.Remove(tid);
            }
            References = totalRefs;
            Misses = totalMisses;
        }

        static string OpenFailure(int errno) => errno switch
        {
            1 or 13 => "not permitted (see /proc/sys/kernel/perf_event_paranoid)",
            2 or 95 => "no hardware cache counters on this machine (a VM?)",
            38 => "perf_event_open not in this kernel",
            _ => "perf_event_open failed, errno " + errno,
        };

        unsafe int Open(int tid, ulong config, out int errno)
        {
            byte* attr = stackalloc byte[AttrSize];
            new Span<byte>(attr, AttrSize).Clear();
            *(uint*)(attr + 0) = PerfTypeHardware;
            *(uint*)(attr + 4) = AttrSize;
            *(ulong*)(attr + 8) = config;
            *(ulong*)(attr + 40) = ExcludeKernelAndHv;
            long fd = syscall(_syscall, (IntPtr)attr, tid, -1, -1, 0);
            errno = fd < 0 ? Marshal.GetLastPInvokeError() : 0;
            return (int)fd;
        }

        static unsafe ulong Read(int fd)
        {
            ulong value = 0;
            return read(fd, &value, sizeof(ulong)) == sizeof(ulong) ? value : 0;
        }

        void Stop(string reason)
        {
            CloseAll();
            Unavailable = reason;
        }

        void CloseAll()
        {
            foreach (var fds in _threads.Values)
            {
                close(fds.Refs);
                close(fds.Misses);
            }
            _threads.Clear();
        }

        public void Dispose()
        {
            CloseAll();
            Unavailable ??= "stopped";
        }

        /// <summary>Misses as a share of references (0..1) between two samples; null with no references.</summary>
        public static double? MissRatio(ulong references, ulong misses)
            => references == 0 ? null : Math.Min(1.0, (double)misses / references);

        // Arguments are passed as longs so the variadic syscall() gets full registers on 64-bit; the kernel narrows them itself.
        [DllImport("libc", SetLastError = true)]
        static extern long syscall(long number, IntPtr attr, long pid, long cpu, long groupFd, long flags);

        [DllImport("libc", SetLastError = true)]
        static extern unsafe nint read(int fd, void* buffer, nint count);

        [DllImport("libc")]
        static extern int close(int fd);
    }
}
