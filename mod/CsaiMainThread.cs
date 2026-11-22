using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public class CsaiMainThread : MonoBehaviour
    {
        private const int AnswerLimitMs = 30000;
        private const int CancelCleanupWaitMs = 2000;

        private static readonly Queue<IEnumerator> s_waiting = new Queue<IEnumerator>();
        private static CsaiMainThread s_instance;

        public static void Install()
        {
            if (s_instance == null)
                s_instance = new GameObject("CSAI main thread").AddComponent<CsaiMainThread>();
        }

        public static void Uninstall()
        {
            if (s_instance != null)
                Destroy(s_instance.gameObject);
            s_instance = null;
        }

        public static void RunOverFrames(IEnumerator routine, int timeoutMs = AnswerLimitMs)
        {
            Exception error = null;
            ManualResetEvent done = new ManualResetEvent(false);
            bool[] cancelled = { false };
            IEnumerator guarded = Guard(routine, cancelled, failure => error = failure, () => done.Set());
            lock (s_waiting)
                s_waiting.Enqueue(guarded);

            if (!done.WaitOne(timeoutMs))
            {
                cancelled[0] = true;
                done.WaitOne(CancelCleanupWaitMs);
                throw new TimeoutException($"the game's main thread did not answer within {timeoutMs / 1000} s");
            }
            if (error != null)
                throw error;
        }

        public static void Post(IEnumerator routine)
        {
            IEnumerator wrapped = GuardFireAndForget(routine);
            lock (s_waiting)
                s_waiting.Enqueue(wrapped);
        }

        private void Update()
        {
            lock (s_waiting)
            {
                while (s_waiting.Count > 0)
                    StartCoroutine(s_waiting.Dequeue());
            }
        }

        private static IEnumerator Guard(IEnumerator routine, bool[] cancelled, Action<Exception> onError, Action onFinished)
        {
            try
            {
                while (!cancelled[0])
                {
                    object step;
                    try
                    {
                        if (!routine.MoveNext())
                            break;
                        step = routine.Current;
                    }
                    catch (Exception e)
                    {
                        onError(e);
                        break;
                    }
                    yield return step;
                }
            }
            finally
            {
                try
                {
                    (routine as IDisposable)?.Dispose();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                onFinished();
            }
        }

        private static IEnumerator GuardFireAndForget(IEnumerator routine)
        {
            while (true)
            {
                object step;
                try
                {
                    if (!routine.MoveNext())
                        yield break;
                    step = routine.Current;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    yield break;
                }
                yield return step;
            }
        }
    }
}
