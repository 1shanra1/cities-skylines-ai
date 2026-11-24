using System;
using System.Threading;
using ColossalFramework;
using ICities;

namespace CitiesSkylinesAI
{
    public class CsaiClock : ThreadingExtensionBase
    {
        private const int FastestSpeed = 3;
        private const uint NoStopFrame = 0;
        private const int ProgressCheckIntervalMs = 500;
        private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

        private static volatile uint s_stopFrame = NoStopFrame;
        private static volatile bool s_bailoutOffered;
        private static volatile bool s_disableDespawning;
        private static volatile int s_lastBlockedVehicles;
        private const byte MaxBlockedCounterWhenNoDespawn = 80;
        private static readonly ManualResetEvent s_stopFrameReached = new ManualResetEvent(false);

        public static bool DisableDespawning
        {
            get => s_disableDespawning;
            set
            {
                s_disableDespawning = value;
                if (!value)
                    s_lastBlockedVehicles = 0;
            }
        }

        public static int LastBlockedVehicles => s_lastBlockedVehicles;

        private static SimulationManager Simulation => Singleton<SimulationManager>.instance;

        public static uint CurrentFrame => Simulation.m_currentFrameIndex;

        public static bool IsPaused => Simulation.SimulationPaused;

        public static bool IsHeldByPopUp => Simulation.ForcedSimulationPaused;

        public static DateTime DateAt(uint frame) => Simulation.FrameToTime(frame);

        public static uint FramesIn(double days) =>
            (uint)Math.Ceiling(days * TimeSpan.TicksPerDay / Simulation.m_timePerFrame.Ticks);

        public static void Pause() => Simulation.SimulationPaused = true;

        public static ClockRun Run(uint frames)
        {
            uint startFrame = CurrentFrame;
            if (CsaiPopUps.IsBailoutOffered())
            {
                Pause();
                return new ClockRun(startFrame, startFrame, completed: false, popUpsClosed: 0, bailoutOffered: true);
            }

            s_bailoutOffered = false;
            s_stopFrameReached.Reset();
            s_stopFrame = startFrame + frames;
            ResumeAtFastestSpeed();

            bool reachedStop = WaitForStopFrameUnlessStalled(out int popUpsClosed);
            CsaiPopUps.CloseStoryMessagePanelIfOpen();
            bool bailout = s_bailoutOffered || CsaiPopUps.IsBailoutOffered();
            bool completed = reachedStop && !bailout;
            if (!completed)
            {
                s_stopFrame = NoStopFrame;
                Pause();
            }
            return new ClockRun(startFrame, CurrentFrame, completed, popUpsClosed, bailout);
        }

        public override void OnAfterSimulationFrame()
        {
            if (s_disableDespawning && (CurrentFrame & 7u) == 0u)
                ClampBlockedVehicleCounters();

            uint stopFrame = s_stopFrame;
            if (stopFrame == NoStopFrame)
                return;
            CsaiTelemetry.SampleIfWeeklyDue();
            if (CsaiPopUps.IsBailoutOffered())
            {
                Pause();
                s_bailoutOffered = true;
                s_stopFrame = NoStopFrame;
                s_stopFrameReached.Set();
                return;
            }
            if (CurrentFrame < stopFrame)
                return;
            Pause();
            s_stopFrame = NoStopFrame;
            s_stopFrameReached.Set();
        }

        private static void ClampBlockedVehicleCounters()
        {
            VehicleManager vm = Singleton<VehicleManager>.instance;
            if (vm == null)
                return;
            Vehicle[] buffer = vm.m_vehicles.m_buffer;
            if (buffer == null)
                return;
            const Vehicle.Flags spawnedAlive = Vehicle.Flags.Created | Vehicle.Flags.Spawned;
            const Vehicle.Flags mask = spawnedAlive | Vehicle.Flags.Deleted;
            int stuck = 0;
            for (int i = 1; i < buffer.Length; i++)
            {
                if ((buffer[i].m_flags & mask) != spawnedAlive)
                    continue;
                if (buffer[i].m_blockCounter >= MaxBlockedCounterWhenNoDespawn)
                {
                    buffer[i].m_blockCounter = MaxBlockedCounterWhenNoDespawn;
                    stuck++;
                }
            }
            s_lastBlockedVehicles = stuck;
        }

        private static void ResumeAtFastestSpeed()
        {
            Simulation.SelectedSimulationSpeed = FastestSpeed;
            Simulation.SimulationPaused = false;
        }

        private static void WaitUntilReleasedByPopUp()
        {
            DateTime giveUp = DateTime.UtcNow + StallLimit;
            while (IsHeldByPopUp && DateTime.UtcNow < giveUp)
                Thread.Sleep(ProgressCheckIntervalMs / 10);
        }

        private static bool WaitForStopFrameUnlessStalled(out int popUpsClosed)
        {
            popUpsClosed = 0;
            uint lastSeenFrame = CurrentFrame;
            DateTime lastProgress = DateTime.UtcNow;
            while (!s_stopFrameReached.WaitOne(ProgressCheckIntervalMs))
            {
                if (s_bailoutOffered || CsaiPopUps.IsBailoutOffered())
                {
                    s_bailoutOffered = true;
                    return false;
                }
                if (CurrentFrame != lastSeenFrame)
                {
                    lastSeenFrame = CurrentFrame;
                    lastProgress = DateTime.UtcNow;
                }
                else if (IsHeldByPopUp && CsaiPopUps.CloseMilestonePanelIfOpen())
                {
                    popUpsClosed++;
                    WaitUntilReleasedByPopUp();
                    ResumeAtFastestSpeed();
                    lastProgress = DateTime.UtcNow;
                }
                else if (DateTime.UtcNow - lastProgress > StallLimit)
                {
                    return false;
                }
                CsaiPopUps.CloseStoryMessagePanelIfOpen();
            }
            return true;
        }
    }

    public struct ClockRun
    {
        public readonly uint StartFrame;
        public readonly uint EndFrame;
        public readonly bool Completed;
        public readonly int PopUpsClosed;
        public readonly bool BailoutOffered;

        public ClockRun(uint startFrame, uint endFrame, bool completed, int popUpsClosed, bool bailoutOffered)
        {
            PopUpsClosed = popUpsClosed;
            StartFrame = startFrame;
            EndFrame = endFrame;
            Completed = completed;
            BailoutOffered = bailoutOffered;
        }

        public uint FramesRun => EndFrame - StartFrame;
    }
}
