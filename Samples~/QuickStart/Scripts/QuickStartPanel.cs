using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Hysf.Core.Samples.QuickStart
{
    /// <summary>演示如何接收打开参数并响应 UI 生命周期。</summary>
    public sealed class QuickStartPanel : UIBase, IUIParameterReceiver<string>
    {
        [SerializeField, Tooltip("显示界面打开参数的可选文本组件。")]
        private Text label;

        private string title;

        public void SetParameters(string parameters)
        {
            title = parameters;
        }

        protected override void OnOpened()
        {
            if (label != null)
            {
                label.text = title;
            }

            CoreLog.Log("QuickStart", $"打开界面：{title}", this);
        }

        protected override Task OnClosingAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        protected override void OnClosed()
        {
            CoreLog.Log("QuickStart", $"关闭界面：{title}", this);
        }
    }
}
