namespace MedvedControl
{
    internal enum CloseAction { HideToTray, ConfirmExit, Exit }

    // Hiding must never stop device services or dispose the icon.
    internal static class DesktopLifetime
    {
#if SERVER_UPDATE
        internal const bool DefaultUseTray = true;
#else
        internal const bool DefaultUseTray = false;
#endif
        internal static CloseAction Decide(bool userClose, bool useTray, bool explicitExit, bool approved)
        {
            if (approved || !userClose) return CloseAction.Exit;
            if (useTray && !explicitExit) return CloseAction.HideToTray;
            return CloseAction.ConfirmExit;
        }
        internal static bool AcquireIfInstanceExits(System.Threading.Mutex mutex,System.Threading.WaitHandle handled,int timeoutMilliseconds)
        {
            try {return System.Threading.WaitHandle.WaitAny(new System.Threading.WaitHandle[]{mutex,handled},timeoutMilliseconds)==0;}
            catch(System.Threading.AbandonedMutexException){return true;}
        }
        internal const string ExitMessage = "При выходе Центр выключит подсветку подключённых KD87A и NumPad. Сохранённые Fn-привязки и макросы продолжат работать. Часы и индикатор NUM на LCD будут скрыты.\n\nЗакрыть Центр управления?";
    }
}
