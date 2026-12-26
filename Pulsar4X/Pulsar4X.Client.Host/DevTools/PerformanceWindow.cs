using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Engine;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Movement;

using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{

    public class PerformanceWindow : UniquePulsarGuiWindow<PerformanceWindow>
    {
        Stopwatch _sw = new Stopwatch();

        SystemState? _systemState;

        float largestGFPS = 0;
        int largestIndex = 0;

        float _currentGFPS;
        int _gameRateIndex = 0;
        float[] _gameRates = new float[80];
        DateTime _lastSampledGameTime;

        float _currentFPS;
        int _frameRateIndex = 0;
        float[] _frameRates = new float[80];

        float _currentSFPS;
        int _systemRateIndex = 0;
        float[] _systemRates = new float[80];
        DateTime _lastSampledSystemTime;
        float largestSFPS = 0;
        int largestSysIndex = 0;

        // Cache misses (perf_event): off until ticked, sampled twice a second while on.
        bool _countCache;
        CacheMissCounter? _cache;
        readonly Stopwatch _cacheClock = new Stopwatch();
        ulong _cacheLastRefs, _cacheLastMisses;
        double _cacheRefsPerSec, _cacheMissesPerSec;
        double? _cacheRatio;
        int _cacheRatioIndex = 0;
        float[] _cacheRatios = new float[80];

        private List<(string txt, double time, double count)> _callData = new List<(string txt, double time, double count)>();


        private PerformanceWindow()
        {
            // TODO: fix this
            // _dataBlobTypes = new Type[EntityManager.DataBlobTypes.Count];
            // _dataBlobTypeStrings = new String[EntityManager.DataBlobTypes.Count];

            // int i = 0;
            // foreach (var kvp in EntityManager.DataBlobTypes)
            // {
            //     _dataBlobTypes[i]=kvp.Key;
            //     _dataBlobTypeStrings[i] = kvp.Key.Name;
            //     i++;
            // }
        }
        internal static PerformanceWindow GetInstance()
        {
            if(!_uiState.WindowManager.TryGetUniqueWindow<PerformanceWindow>(out var window))
            {
                window = _uiState.WindowManager.AddUniqueWindow(new PerformanceWindow());
            }

            if (_uiState.IsGameLoaded && !string.IsNullOrEmpty(_uiState.SelectedStarSystemId))
            {
                // TODO: Remove dependency on GameLifecycle singleton.
                window._systemState = GameLifecycle.Instance?.SelectedSystemState;
            }
            else
            {
                window._systemState = null;
            }
            return window;
        }


        static void DrawMemoryAndTextures()
        {
            if (!ImGui.CollapsingHeader("Memory & SDL Textures", ImGuiTreeNodeFlags.DefaultOpen))
                return;
            const double mib = 1048576.0;
            var (rss, gc) = Pulsar4X.Client.Rendering.SdlTextureTracker.LastMemory;
            if (rss == 0)
            {
                rss = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
                gc = GC.GetTotalMemory(false);
            }
            var (texCount, texBytes) = Pulsar4X.Client.Rendering.SdlTextureTracker.LiveTextures();
            var (surfCount, surfBytes) = Pulsar4X.Client.Rendering.SdlTextureTracker.LiveSurfaces();
            ImGui.Text($"Process RSS: {rss / mib:0} MiB    Managed GC heap: {gc / mib:0} MiB");
            ImGui.Text($"Live SDL textures: {texCount} (~{texBytes / mib:0.0} MiB)    Live SDL surfaces: {surfCount} (~{surfBytes / mib:0.0} MiB)");
            ImGui.TextDisabled($"Spikes are logged to {Pulsar4X.Client.Rendering.SdlTextureTracker.LogPath}");

            void Table(string id, System.Collections.Generic.List<Pulsar4X.Client.Rendering.SdlTextureTagStats> rows)
            {
                if (!ImGui.BeginTable(id, 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
                    return;
                ImGui.TableSetupColumn("Tag");
                ImGui.TableSetupColumn("Live");
                ImGui.TableSetupColumn("Created");
                ImGui.TableSetupColumn("Destroyed");
                ImGui.TableSetupColumn("Est. MiB");
                ImGui.TableHeadersRow();
                foreach (var row in rows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.Text(row.Tag);
                    ImGui.TableNextColumn(); ImGui.Text(row.LiveCount.ToString());
                    ImGui.TableNextColumn(); ImGui.Text(row.TotalCreated.ToString());
                    ImGui.TableNextColumn(); ImGui.Text(row.TotalDestroyed.ToString());
                    ImGui.TableNextColumn(); ImGui.Text((row.LiveBytes / mib).ToString("0.00"));
                }
                ImGui.EndTable();
            }

            ImGui.Text("Textures by source:");
            Table("##sdltextures", Pulsar4X.Client.Rendering.SdlTextureTracker.Snapshot());
            var surfaces = Pulsar4X.Client.Rendering.SdlTextureTracker.SurfaceSnapshot();
            if (surfaces.Count > 0)
            {
                ImGui.Text("Surfaces by source:");
                Table("##sdlsurfaces", surfaces);
            }
            ImGui.Separator();
        }

        void DrawCacheMisses()
        {
            if (!ImGui.CollapsingHeader("CPU Cache Misses"))
                return;
            if (ImGui.Checkbox("Count cache misses (Linux perf_event)", ref _countCache))
            {
                _cache?.Dispose();
                _cache = null;
                if (_countCache)
                {
                    _cache = new CacheMissCounter();
                    _cacheLastRefs = _cache.References;
                    _cacheLastMisses = _cache.Misses;
                    _cacheRefsPerSec = _cacheMissesPerSec = 0;
                    _cacheRatio = null;
                    Array.Clear(_cacheRatios);
                    _cacheClock.Restart();
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Last-level cache references and misses of every game thread, user space only.\nOff by default: each thread holds two counters while on.");
            if (_cache == null)
                return;
            if (_cache.Unavailable != null)
            {
                ImGui.TextDisabled("Unavailable: " + _cache.Unavailable);
                return;
            }

            double seconds = _cacheClock.Elapsed.TotalSeconds;
            if (seconds >= 0.5)
            {
                _cache.Sample();
                ulong refs = _cache.References - _cacheLastRefs;
                ulong misses = _cache.Misses - _cacheLastMisses;
                _cacheLastRefs = _cache.References;
                _cacheLastMisses = _cache.Misses;
                _cacheRefsPerSec = refs / seconds;
                _cacheMissesPerSec = misses / seconds;
                _cacheRatio = CacheMissCounter.MissRatio(refs, misses);
                _cacheRatios[_cacheRatioIndex] = (float)((_cacheRatio ?? 0) * 100);
                _cacheRatioIndex = (_cacheRatioIndex + 1) % _cacheRatios.Length;
                _cacheClock.Restart();
                if (_cache.Unavailable != null)
                    return;
            }

            ImGui.TextUnformatted($"Misses: {_cacheMissesPerSec / 1e6:0.00} M/s    References: {_cacheRefsPerSec / 1e6:0.00} M/s");
            string ratio = _cacheRatio is double r ? $"{r * 100:0.0}%" : "-";
            ImGui.TextUnformatted("Miss ratio: " + ratio);
            ImGui.TextUnformatted($"Totals: {_cache.Misses:N0} misses of {_cache.References:N0} references");
            ImGui.PlotLines("Miss % ##CachePlot", ref _cacheRatios[0], _cacheRatios.Length, _cacheRatioIndex, ratio, 0f, 100f, new Vector2(248, 60), sizeof(float));
        }

        void SetFrameRateArray()
        {
            _currentFPS = ImGui.GetIO().Framerate;
            _frameRates[_frameRateIndex] = _currentFPS;
            if (_frameRateIndex < _frameRates.Length - 1)
                _frameRateIndex++;
            else
                _frameRateIndex = 0;

        }

        internal override void Display()
        {
            if (!IsActive || _systemState == null || GameLifecycle.Instance?.Game == null) return;

            using (var w = Window.Scope("Performance Display"))
            {
                if (w.Visible)
                {
                    SetFrameRateArray();
                    SampleGameTickRate();
                    SampleSystemTickRate();
                    ImGui.Text("Global Tick: "); ImGui.SameLine();
                    var t_lpt = GameLifecycle.Instance!.Game!.TimePulse.LastProcessingTime.TotalMilliseconds;
                    var t_tf = GameLifecycle.Instance!.Game!.TimePulse.TickFrequency.TotalMilliseconds;
                    var txt_lpt = t_lpt.ToString();
                    var col = new Vector4(0, 1, 0, 1);
                    if (t_lpt > GameLifecycle.Instance!.Game!.TimePulse.TickFrequency.TotalMilliseconds)
                        col = new Vector4(1, 0, 0, 1);
                    ImGui.Text(txt_lpt); ImGui.SameLine();
                    var overtime = t_lpt - t_tf;
                    ImGui.TextColored(col, overtime.ToString());

                    System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess();
                    ImGui.Text("Physical mem usage:"); ImGui.SameLine();
                    ImGui.Text((p.WorkingSet64 / 1048576).ToString() + "MiB");
                    ImGui.Text("Paged system mem size:"); ImGui.SameLine();
                    ImGui.Text((p.PagedSystemMemorySize64 / 1048576).ToString() + "MiB");
                    ImGui.Text("Paged mem size:"); ImGui.SameLine();
                    ImGui.Text((p.PagedMemorySize64 / 1048576).ToString() + "MiB");

                    DrawMemoryAndTextures();
                    DrawCacheMisses();

                    ImGui.BeginGroup();

                    //plot vars: (label, values, valueOffset, overlayText, scaleMin, scaleMax, graphSize, Stride)
                    //core game processing rate.
                    //ImGui.PlotHistogram("##GRHistogram", _gameRatesDisplay, 10, _timeSpan.TotalSeconds.ToString(), 0, 1f, new ImVec2(0, 80), sizeof(float));
                    //ImGui.PlotHistogram("##GRHistogram1", _gameRatesDisplay, 0 , _timeSpan.TotalSeconds.ToString(), 0, 1f, new ImVec2(0, 80), sizeof(float));
                    //string label, ref float values...
                    //ImGui.PlotHistogram(
                    ImGui.PlotHistogram("Game Tick ##GTHistogram", ref _gameRates[0], _gameRates.Length, _gameRateIndex, _currentGFPS.ToString(), 0f, largestGFPS, new System.Numerics.Vector2(248, 60), sizeof(float));
                    ImGui.PlotLines("Game Tick ##GTPlotlines", ref _gameRates[0], _gameRates.Length, _gameRateIndex, _currentGFPS.ToString(), 0, largestGFPS, new System.Numerics.Vector2(248, 60), sizeof(float));
                    //current star system processing rate.
                    ImGui.PlotHistogram("System Tick ##STHistogram", ref _systemRates[0], _systemRates.Length, _systemRateIndex, _currentSFPS.ToString(), 0f, largestSFPS, new System.Numerics.Vector2(248, 60), sizeof(float));
                    ImGui.PlotLines("System Tick ##STPlotlines", ref _systemRates[0], _systemRates.Length, _systemRateIndex, _currentSFPS.ToString(), 0, largestSFPS, new System.Numerics.Vector2(248, 60), sizeof(float));
                    //ui framerate
                    ImGui.PlotHistogram("Frame Rate ##FPSHistogram", ref _frameRates[0], _frameRates.Length, _frameRateIndex, _currentFPS.ToString(), 0f, 10000, new System.Numerics.Vector2(248, 60), sizeof(float));

                    ImGui.EndGroup();

                    ImGui.SameLine();

                    ImGui.BeginGroup();

                    if (ImGui.CollapsingHeader("Profile Markers"))
                    {
                        foreach(var (key, value) in Profiler.Metrics)
                        {
                            ImGui.Text(key);
                            ImGui.SameLine();
                            ImGui.Text(value.Last.TotalMilliseconds.ToString("0.00ms"));
                        }
                    }

                    ImGui.EndGroup();

                    var data = _systemState.StarSystem.ManagerSubpulses.Performance.GetLatestEntry();
                    ImGui.Text($"StarSystemID: {_systemState.StarSystem.ID}");
                    ImGui.Columns(4, "##performance", true);
                    ImGui.SetColumnWidth(0, 160);
                    ImGui.SetColumnWidth(1, 64);
                    ImGui.SetColumnWidth(2, 128);
                    ImGui.SetColumnWidth(3, 128);


                    ImGui.Text("Name"); ImGui.NextColumn();
                    ImGui.Text("Count"); ImGui.NextColumn();
                    ImGui.Text("Run Time"); ImGui.NextColumn();
                    ImGui.Text("Average"); ImGui.NextColumn();
                    string str = "";
                    foreach (var (key, values) in data.TimesById)
                    {

                        ImGui.Text(key);
                        ImGui.NextColumn();
                        ImGui.Text( values.times.Count.ToString());

                        ImGui.NextColumn();
                        str = $"{(values.sum):0.00}ms";
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetColumnWidth() - ImGui.CalcTextSize(str).X - ImGui.GetScrollX() - 2 * ImGui.GetStyle().ItemSpacing.X);
                        ImGui.Text(str);
                        ImGui.NextColumn();
                        str = $"{(values.sum / values.times.Count):0.00}ms";
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetColumnWidth() - ImGui.CalcTextSize(str).X - ImGui.GetScrollX() - 2 * ImGui.GetStyle().ItemSpacing.X);
                        ImGui.Text( str );
                        ImGui.NextColumn();
                    }
                    ImGui.Columns(1);
                    ImGui.Text($"    IsProcecssing: {_systemState.StarSystem.ManagerSubpulses.IsProcessing}");
                    ImGui.Text($"    CurrentProcess: {_systemState.StarSystem.ManagerSubpulses.CurrentProcess}");
                    ImGui.Text($"    Last Total ProcessTime: {data.FullIntervalTime}");

                    var numDB = _systemState.StarSystem.GetAllDataBlobsOfType<OrbitDB>().Count;
                    ImGui.Text($"ObitDB Count: {numDB}");
                    numDB = _systemState.StarSystem.GetAllDataBlobsOfType<NewtonMoveDB>().Count;
                    ImGui.Text($"NewtonMoveDB Count: {numDB}");
                    numDB = _systemState.StarSystem.GetAllDataBlobsOfType<SensorAbilityDB>().Count;
                    ImGui.Text($"SensorAbilityDB Count: {numDB}");


                    if(ImGui.CollapsingHeader("All Systems"))
                    {
                        foreach (var starsys in GameLifecycle.Instance!.Game!.Systems)
                        {
                            ImGui.Text(((StarSystem)starsys).ID.ToString());
                            ImGui.Text($"    IsProcecssing: {starsys.ManagerSubpulses.IsProcessing}");
                            ImGui.Text($"    CurrentProcess: {starsys.ManagerSubpulses.CurrentProcess}");
                            ImGui.Text($"    Last Total ProcessTime: {starsys.ManagerSubpulses.Performance.GetLatestEntry().FullIntervalTime}");

                        }
                    }


                    if (ImGui.CollapsingHeader("Call Times"))
                    {



                        if (ImGui.Button("Time"))
                        {
                            _callData = new List<(string txt, double time, double count)>();
                            _sw.Restart();
                            List<Entity> entites = _systemState.StarSystem.GetAllEntitiesWithDataBlob<OrbitDB>();
                            _sw.Stop();
                            _callData.Add((
                                  "Using GetEntitysWithDatablob\n {0,0} ticks to retreave {1,24} Entites",
                                  _sw.Elapsed.Ticks,
                                  entites.Count
                                  ));


                            _sw.Restart();
                            var datablobs = _systemState.StarSystem.GetAllDataBlobsOfType<OrbitDB>();
                            _sw.Stop();
                            _callData.Add((
                                              "Using GetAllDataBlobsOfType<T>()\n {0,0} ticks to retreave {1,24} Entites",
                                              _sw.Elapsed.Ticks,
                                              datablobs.Count
                                          ));

                            _sw.Restart();
                            datablobs = _systemState.StarSystem.GetAllDataBlobsOfType<OrbitDB>();
                            _sw.Stop();
                            _callData.Add((
                                              "Using GetAllDataBlobsOfType<T>(int typeIndex)\n {0,0} ticks to retreave {1,24} Entites",
                                              _sw.Elapsed.Ticks,
                                              datablobs.Count
                                          ));


                            var db = datablobs[0];
                            if(db.OwningEntity != null)
                            {
                                _sw.Restart();
                                var ent = db.OwningEntity;
                                _sw.Stop();
                                _callData.Add((
                                                "Using datablob.OwningEntity\n {0,0} ticks to retreave the entity",
                                                _sw.Elapsed.Ticks,
                                                1
                                            ));

                                _sw.Restart();
                                ent.TryGetDataBlob<OrbitDB>(out _);
                                _sw.Stop();
                                _callData.Add((
                                                "Using entity.TryGetDataBlob<T>()\n {0,0} ticks to get db",
                                                _sw.Elapsed.Ticks,
                                                1
                                                ));

                                _sw.Restart();
                                ent.TryGetDataBlob<OrbitDB>(out _);
                                _sw.Stop();
                                _callData.Add((
                                                "Using entity.GetDataBlob<T>(typeIndex)\n {0,0} ticks to get db",
                                                _sw.Elapsed.Ticks,
                                                1
                                            ));


                                _sw.Restart();
                                ent.RemoveDataBlob<OrbitDB>();
                                _sw.Stop();
                                _callData.Add((
                                                "Using entity.RemoveDataBlob<T>()\n {0,0} ticks to remove from entity",
                                                _sw.Elapsed.Ticks,
                                                1
                                            ));

                                _sw.Restart();
                                ent.SetDataBlob(db);
                                _sw.Stop();
                                _callData.Add((
                                                "Using entity.SetDataBlob(db)\n {0,0} ticks to add to entity",
                                                    _sw.Elapsed.Ticks,
                                                    1
                                                ));

                                _sw.Restart();
                                // FIXME: ?
                                //ent.RemoveDataBlob(typeIndex);
                                _sw.Stop();
                                _callData.Add((
                                                    "Using entity.RemoveDataBlob(typeIndex)\n {0,0} ticks to remove from entity",
                                                    _sw.Elapsed.Ticks,
                                                    1
                                                ));

                                _sw.Restart();
                                // FIXME: ?
                                //ent.SetDataBlob(db, typeIndex);
                                _sw.Stop();
                                _callData.Add((
                                                    "Using entity.SetDataBlob(db, typeIndex)\n {0,0} ticks to add to entity",
                                                    _sw.Elapsed.Ticks,
                                                    1
                                                ));
                            }
                        }

                        foreach (var dat in _callData)
                        {
                            string foo = string.Format(dat.txt, dat.time, dat.count);
                            ImGui.Text(foo);
                        }
                    }

                    if (ImGui.Button("Record To File"))
                    {
                        RecordToFile();
                    }
            
                }
            }
        }

        void RecordToFile()
        {
            if(_systemState == null) return;

            var t_lpt = GameLifecycle.Instance!.Game!.TimePulse.LastProcessingTime.TotalMilliseconds;
            var t_tf = GameLifecycle.Instance!.Game!.TimePulse.TickFrequency.TotalMilliseconds;
            var overtime = t_lpt - t_tf;
            var starsysdata = _systemState.StarSystem.ManagerSubpulses.Performance.GetLatestEntry();
            var dirst = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if(dirst == null) throw new InvalidOperationException($"{dirst} cannot be null");
            var dirinf = new System.IO.DirectoryInfo(dirst);
            var dir = dirinf.Parent?.Parent?.Parent?.Parent;
            if(dir == null) throw new InvalidOperationException("dir cannot be null");
            string machine = Environment.MachineName;
            string gitver = AssemblyInfo.GetGitHash();
            string datetime = DateTime.Now.ToString();
            string threaded = string.Format("{0,-28}{1,16}","Threaded:", GameLifecycle.Instance!.Game!.Settings.EnableMultiThreading.ToString());
            string timespan = string.Format("{0,-28}{1,16}","Time Span:" , GameLifecycle.Instance!.Game!.TimePulse.Ticklength.ToString());
            string txt_lpt =  string.Format("{0,-28}{1,16}","Full Process Time:", t_lpt.ToString());

            string sysname = _systemState.StarSystem.NameDB.OwnersName;
            string sysptime = string.Format("{0,0} {1,-24}:{2,15}",sysname, "Time:", starsysdata.FullIntervalTime.ToString("0.0000"));
            var fpath = System.IO.Path.Combine(dir.FullName, "Perflog_" + machine);

            //var sb = StringBuilder(gitver);
            string dataString = "\n" + gitver + "\n"
                                         + datetime + "\n"
                                         + threaded + "\n"
                                         + timespan + "\n"
                                         + txt_lpt + "\n"
                                         + sysptime + "\n";
            foreach (var (key, values) in starsysdata.TimesById)
            {
                dataString += string.Format("{0,-28}:{1,16}", key, values.sum.ToString("0.0000") + "\n");
            }

            dataString += "_________________________________________________";
            //if (!System.IO.File.Exists(fpath))
                //System.IO.File.Create(fpath);
            System.IO.File.AppendAllText(fpath, dataString);
        }

        void SampleGameTickRate()
        {
            DateTime gameTime = GameLifecycle.Instance!.Game!.TimePulse.GameGlobalDateTime;
            if (gameTime == _lastSampledGameTime)
                return;
            _lastSampledGameTime = gameTime;

            _currentGFPS = (float)GameLifecycle.Instance!.Game!.TimePulse.LastSubtickTime.TotalSeconds;
            PushRate(_currentGFPS, _gameRates, ref _gameRateIndex, ref largestGFPS, ref largestIndex);
        }

        void SampleSystemTickRate()
        {
            if (_systemState == null)
                return;

            DateTime systemTime = _systemState.StarSystem.ManagerSubpulses.StarSysDateTime;
            if (systemTime == _lastSampledSystemTime)
                return;
            _lastSampledSystemTime = systemTime;

            _currentSFPS = (float)(_systemState.StarSystem.ManagerSubpulses.Performance.GetLatestEntry().FullIntervalTime / 1000.0);
            PushRate(_currentSFPS, _systemRates, ref _systemRateIndex, ref largestSFPS, ref largestSysIndex);
        }

        static void PushRate(float value, float[] rates, ref int rateIndex, ref float largest, ref int largestAge)
        {
            if (value > largest)
            {
                largest = value;
                largestAge = 0;
            }
            else if (largestAge == rates.Length)
            {
                largest = value;
                foreach (var item in rates)
                {
                    if (item > largest)
                        largest = item;
                }
            }
            else
            {
                largestAge++;
            }

            rates[rateIndex] = value;
            if (rateIndex >= rates.Length - 1)
                rateIndex = 0;
            else
                rateIndex++;
        }
    }
}