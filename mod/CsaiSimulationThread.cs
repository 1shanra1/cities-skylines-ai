using System;
using System.Threading;
using ColossalFramework;

namespace CitiesSkylinesAI
{
    public static class CsaiSimulationThread
    {
        private const int AnswerLimitMs = 5000;

        public static T Run<T>(Func<T> work)
        {
            T result = default(T);
            Exception error = null;
            ManualResetEvent done = new ManualResetEvent(false);
            Singleton<SimulationManager>.instance.AddAction(() =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    error = e;
                }
                finally
                {
                    done.Set();
                }
            });

            if (!done.WaitOne(AnswerLimitMs))
                throw new TimeoutException($"the simulation thread did not answer within {AnswerLimitMs / 1000} s");
            if (error != null)
                throw error;
            return result;
        }
    }
}
