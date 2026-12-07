// IL2CPP build only. A small, fully managed stand-in for Cysharp UniTask.
//
// On IL2CPP the game's UniTask is an interop proxy: C# async methods can't return it (no managed async builder) and its
// awaiters don't implement INotifyCompletion. The shared code only needs a tiny part of UniTask (async methods returning
// UniTask / UniTask<T> / UniTaskVoid, Yield, DelayFrame, CompletedTask, Forget), so this file provides exactly that in the
// same namespace. Every continuation runs on Unity's main thread, pumped by UniTaskShim.Tick() from the host's Update
// (CoreCLR has no Unity SynchronizationContext, so plain Tasks would resume on thread-pool threads and crash Unity calls).
// The game's real UniTask stays reachable through the "il2cppunitask" extern alias (see Il2CppUniTaskAwait.cs).

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Cysharp.Threading.Tasks
{
    public enum UniTaskStatus
    {
        Pending = 0,
        Succeeded = 1,
        Faulted = 2,
        Canceled = 3,
    }

    /// <summary>Completion state shared by a task, its awaiters and its builder.</summary>
    internal class ShimPromise
    {
        public UniTaskStatus Status;
        public ExceptionDispatchInfo Error;
        private Action _continuation;

        public bool IsCompleted => Status != UniTaskStatus.Pending;

        public void OnCompleted(Action continuation)
        {
            if (continuation == null) return;
            if (IsCompleted) { continuation(); return; }
            _continuation += continuation;
        }

        public void TrySetResult()
        {
            if (IsCompleted) return;
            Status = UniTaskStatus.Succeeded;
            Fire();
        }

        public void TrySetException(Exception ex)
        {
            if (IsCompleted) return;
            Status = ex is OperationCanceledException ? UniTaskStatus.Canceled : UniTaskStatus.Faulted;
            Error = ExceptionDispatchInfo.Capture(ex);
            Fire();
        }

        public void ThrowIfFailed()
        {
            if (Status == UniTaskStatus.Faulted || Status == UniTaskStatus.Canceled) Error?.Throw();
        }

        private void Fire()
        {
            var c = _continuation;
            _continuation = null;
            c?.Invoke();
        }
    }

    internal sealed class ShimPromise<T> : ShimPromise
    {
        public T Result;

        public void TrySetResult(T value)
        {
            if (IsCompleted) return;
            Result = value;
            TrySetResult();
        }
    }

    /// <summary>Main-thread frame scheduler behind Yield / DelayFrame and the polling of the game's own UniTasks.</summary>
    public static class UniTaskShim
    {
        private struct FrameWait
        {
            public int Frames;
            public ShimPromise Promise;
        }

        private static readonly List<FrameWait> s_frameWaits = new List<FrameWait>(16);
        private static readonly List<Func<bool>> s_polls = new List<Func<bool>>(8);
        private static readonly List<FrameWait> s_readyWaits = new List<FrameWait>(16);

        internal static UniTask WaitFrames(int frames)
        {
            var p = new ShimPromise();
            s_frameWaits.Add(new FrameWait { Frames = Math.Max(1, frames), Promise = p });
            return new UniTask(p);
        }

        /// <summary>Registers a check run every frame until it returns true.</summary>
        internal static void AddPoll(Func<bool> poll) => s_polls.Add(poll);

        /// <summary>Called once per frame on the main thread (RaceMenuHostBehaviour.Update).</summary>
        public static void Tick()
        {
            if (s_frameWaits.Count > 0)
            {
                s_readyWaits.Clear();
                for (int i = s_frameWaits.Count - 1; i >= 0; i--)
                {
                    var w = s_frameWaits[i];
                    w.Frames--;
                    if (w.Frames <= 0)
                    {
                        s_readyWaits.Add(w);
                        s_frameWaits.RemoveAt(i);
                    }
                    else s_frameWaits[i] = w;
                }
                // Resume in registration order; continuations may register new waits (handled next frame)
                for (int i = s_readyWaits.Count - 1; i >= 0; i--)
                    Run(s_readyWaits[i].Promise.TrySetResult);
            }

            for (int i = s_polls.Count - 1; i >= 0; i--)
            {
                var poll = s_polls[i];
                bool done;
                try { done = poll(); }
                catch (Exception ex) { LogError(ex); done = true; }
                if (done) s_polls.Remove(poll);
            }
        }

        private static void Run(Action a)
        {
            try { a(); }
            catch (Exception ex) { LogError(ex); }
        }

        internal static void LogError(Exception ex)
        {
            try { RacemenuAvalon.Plugin.Log?.LogError($"[UniTaskShim] {ex}"); }
            catch { }
        }
    }

    // =========================================================================
    // UniTask
    // =========================================================================

    [AsyncMethodBuilder(typeof(AsyncUniTaskMethodBuilder))]
    public readonly struct UniTask
    {
        private readonly ShimPromise _promise;

        internal UniTask(ShimPromise promise) { _promise = promise; }

        public static UniTask CompletedTask => default;
        public UniTaskStatus Status => _promise?.Status ?? UniTaskStatus.Succeeded;

        public static UniTask Yield() => UniTaskShim.WaitFrames(1);
        public static UniTask NextFrame() => UniTaskShim.WaitFrames(1);
        public static UniTask DelayFrame(int delayFrameCount) => UniTaskShim.WaitFrames(delayFrameCount);

        public static UniTask FromException(Exception ex)
        {
            var p = new ShimPromise();
            p.TrySetException(ex);
            return new UniTask(p);
        }

        public Awaiter GetAwaiter() => new Awaiter(_promise);

        /// <summary>Fire and forget: exceptions are logged instead of being lost.</summary>
        public void Forget()
        {
            var p = _promise;
            if (p == null) return;
            p.OnCompleted(() =>
            {
                if (p.Error != null) UniTaskShim.LogError(p.Error.SourceException);
            });
        }

        public readonly struct Awaiter : ICriticalNotifyCompletion
        {
            private readonly ShimPromise _p;
            internal Awaiter(ShimPromise p) { _p = p; }
            public bool IsCompleted => _p == null || _p.IsCompleted;
            public void GetResult() => _p?.ThrowIfFailed();
            public void OnCompleted(Action continuation) { if (_p == null) continuation?.Invoke(); else _p.OnCompleted(continuation); }
            public void UnsafeOnCompleted(Action continuation) { if (_p == null) continuation?.Invoke(); else _p.OnCompleted(continuation); }
        }
    }

    [AsyncMethodBuilder(typeof(AsyncUniTaskMethodBuilder<>))]
    public readonly struct UniTask<T>
    {
        private readonly ShimPromise<T> _promise;
        private readonly T _result;

        internal UniTask(ShimPromise<T> promise) { _promise = promise; _result = default; }
        public UniTask(T result) { _promise = null; _result = result; }

        public UniTaskStatus Status => _promise?.Status ?? UniTaskStatus.Succeeded;
        public Awaiter GetAwaiter() => new Awaiter(_promise, _result);

        public void Forget()
        {
            var p = _promise;
            if (p == null) return;
            p.OnCompleted(() =>
            {
                if (p.Error != null) UniTaskShim.LogError(p.Error.SourceException);
            });
        }

        public static implicit operator UniTask(UniTask<T> t)
        {
            if (t._promise == null) return UniTask.CompletedTask;
            return new UniTask(t._promise);
        }

        public readonly struct Awaiter : ICriticalNotifyCompletion
        {
            private readonly ShimPromise<T> _p;
            private readonly T _r;
            internal Awaiter(ShimPromise<T> p, T r) { _p = p; _r = r; }
            public bool IsCompleted => _p == null || _p.IsCompleted;
            public T GetResult()
            {
                if (_p == null) return _r;
                _p.ThrowIfFailed();
                return _p.Result;
            }
            public void OnCompleted(Action continuation) { if (_p == null) continuation?.Invoke(); else _p.OnCompleted(continuation); }
            public void UnsafeOnCompleted(Action continuation) { if (_p == null) continuation?.Invoke(); else _p.OnCompleted(continuation); }
        }
    }

    [AsyncMethodBuilder(typeof(AsyncUniTaskVoidMethodBuilder))]
    public readonly struct UniTaskVoid
    {
        public void Forget() { }
    }

    public static class UniTaskExtensions
    {
        public static void Forget(this UniTask task) => task.Forget();
    }

    // =========================================================================
    // Async method builders (struct state machines are boxed once, on the first real await)
    // =========================================================================

    public struct AsyncUniTaskMethodBuilder
    {
        private ShimPromise _promise;
        private IAsyncStateMachine _box;

        public static AsyncUniTaskMethodBuilder Create() => default;

        public UniTask Task
        {
            get
            {
                _promise ??= new ShimPromise();
                return new UniTask(_promise);
            }
        }

        public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
            => stateMachine.MoveNext();

        public void SetStateMachine(IAsyncStateMachine stateMachine) => _box = stateMachine;

        public void SetResult()
        {
            _promise ??= new ShimPromise();
            _promise.TrySetResult();
        }

        public void SetException(Exception exception)
        {
            _promise ??= new ShimPromise();
            _promise.TrySetException(exception);
        }

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _promise ??= new ShimPromise(); // before boxing: the boxed copy and the caller share this promise
            if (_box == null)
            {
                _box = stateMachine;
                _box.SetStateMachine(_box);
            }
            awaiter.OnCompleted(_box.MoveNext);
        }

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _promise ??= new ShimPromise();
            if (_box == null)
            {
                _box = stateMachine;
                _box.SetStateMachine(_box);
            }
            awaiter.UnsafeOnCompleted(_box.MoveNext);
        }
    }

    public struct AsyncUniTaskMethodBuilder<T>
    {
        private ShimPromise<T> _promise;
        private IAsyncStateMachine _box;

        public static AsyncUniTaskMethodBuilder<T> Create() => default;

        public UniTask<T> Task
        {
            get
            {
                _promise ??= new ShimPromise<T>();
                return new UniTask<T>(_promise);
            }
        }

        public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
            => stateMachine.MoveNext();

        public void SetStateMachine(IAsyncStateMachine stateMachine) => _box = stateMachine;

        public void SetResult(T result)
        {
            _promise ??= new ShimPromise<T>();
            _promise.TrySetResult(result);
        }

        public void SetException(Exception exception)
        {
            _promise ??= new ShimPromise<T>();
            _promise.TrySetException(exception);
        }

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _promise ??= new ShimPromise<T>();
            if (_box == null)
            {
                _box = stateMachine;
                _box.SetStateMachine(_box);
            }
            awaiter.OnCompleted(_box.MoveNext);
        }

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _promise ??= new ShimPromise<T>();
            if (_box == null)
            {
                _box = stateMachine;
                _box.SetStateMachine(_box);
            }
            awaiter.UnsafeOnCompleted(_box.MoveNext);
        }
    }

    public struct AsyncUniTaskVoidMethodBuilder
    {
        private IAsyncStateMachine _box;

        public static AsyncUniTaskVoidMethodBuilder Create() => default;
        public UniTaskVoid Task => default;

        public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
            => stateMachine.MoveNext();

        public void SetStateMachine(IAsyncStateMachine stateMachine) => _box = stateMachine;
        public void SetResult() { }
        public void SetException(Exception exception) => UniTaskShim.LogError(exception);

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            if (_box == null)
            {
                _box = stateMachine;
                _box.SetStateMachine(_box);
            }
            awaiter.OnCompleted(_box.MoveNext);
        }

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            if (_box == null)
            {
                _box = stateMachine;
                _box.SetStateMachine(_box);
            }
            awaiter.UnsafeOnCompleted(_box.MoveNext);
        }
    }
}
