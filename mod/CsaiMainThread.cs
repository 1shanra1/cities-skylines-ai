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

        public static void RunOverFrames(IEnumerator routine)
        {
            Exception error = null;
            ManualResetEvent done = new ManualResetEvent(false);
            IEnumerator guarded = Guard(routine, failure => error = failure, () => done.Set());
            lock (s_waiting)
                s_waiting.Enqueue(guarded);

            if (!done.WaitOne(AnswerLimitMs))
                throw new TimeoutException($"the game's main thread did not answer within {AnswerLimitMs / 1000} s");
            if (error != null)
                throw error;
        }

        private void Update()
        {
            lock (s_waiting)
            {
                while (s_waiting.Count > 0)
                    StartCoroutine(s_waiting.Dequeue());
            }
        }

        private static IEnumerator Guard(IEnumerator routine, Action<Exception> onError, Action onFinished)
        {
            while (true)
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
            onFinished();
        }
    }
}
