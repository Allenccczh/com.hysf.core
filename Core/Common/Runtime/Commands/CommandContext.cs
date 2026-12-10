using System;
using System.Collections.Generic;

namespace Core.Common.Commands
{
    /// <summary>向正在执行的命令提供隐式子命令入队能力，并维护当前执行栈。</summary>
    public sealed class CommandContext
    {
        /// <summary>保存当前线程正在执行的命令调用链，栈顶命令拥有新加入的子命令。</summary>
        private readonly Stack<Command> executionStack;

        /// <summary>初始化一个仅供命令调度器使用的空执行上下文。</summary>
        internal CommandContext()
        {
            executionStack = new Stack<Command>();
        }

        /// <summary>获取当前是否正在任一命令回调的执行栈内。</summary>
        internal bool HasActiveCommand => executionStack.Count > 0;

        /// <summary>把命令加入当前回调所属命令的子队列。</summary>
        /// <param name="command">要加入的全新命令；不允许为 null，也不能已经被调度。</param>
        /// <param name="mode">命令相对于同一父级其他子命令的调度方式。</param>
        /// <exception cref="InvalidOperationException">当前不在命令启动或帧更新回调中时抛出。</exception>
        public void Enqueue(
            Command command,
            CommandQueueMode mode = CommandQueueMode.Sequential)
        {
            if (executionStack.Count == 0)
            {
                throw new InvalidOperationException(
                    "Child commands can only be enqueued during a command callback.");
            }

            executionStack.Peek().AddChild(command, mode);
        }

        /// <summary>在指定命令位于执行栈顶的范围内调用无返回值回调。</summary>
        /// <param name="command">本次回调所属的命令。</param>
        /// <param name="callback">要执行的命令回调。</param>
        internal void Invoke(Command command, Action callback)
        {
            executionStack.Push(command);
            try
            {
                callback();
            }
            finally
            {
                PopExpected(command);
            }
        }

        /// <summary>在指定命令位于执行栈顶的范围内调用有返回值回调。</summary>
        /// <typeparam name="TResult">回调返回值类型。</typeparam>
        /// <param name="command">本次回调所属的命令。</param>
        /// <param name="callback">要执行的命令回调。</param>
        /// <returns>命令回调返回的结果。</returns>
        internal TResult Invoke<TResult>(Command command, Func<TResult> callback)
        {
            executionStack.Push(command);
            try
            {
                return callback();
            }
            finally
            {
                PopExpected(command);
            }
        }

        /// <summary>弹出并校验当前命令，保证异常路径也不会遗留错误的隐式父级。</summary>
        /// <param name="expected">预期位于执行栈顶的命令。</param>
        /// <exception cref="InvalidOperationException">执行栈与预期命令不一致时抛出。</exception>
        private void PopExpected(Command expected)
        {
            Command actual = executionStack.Pop();
            if (!ReferenceEquals(actual, expected))
            {
                throw new InvalidOperationException(
                    "The command execution stack was corrupted.");
            }
        }
    }
}
