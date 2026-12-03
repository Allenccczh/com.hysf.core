namespace Core.UI
{
    /// <summary>定义在界面打开前接收强类型业务参数的能力。</summary>
    /// <typeparam name="TParameters">界面接受的参数类型；逆变仅用于消费参数。</typeparam>
    public interface IUIParameterReceiver<in TParameters>
    {
        /// <summary>写入本次打开界面使用的参数。</summary>
        /// <param name="parameters">本次打开请求携带的参数；是否允许为 null 由具体界面约定。</param>
        void SetParameters(TParameters parameters);
    }
}
