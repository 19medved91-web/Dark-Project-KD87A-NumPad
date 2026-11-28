namespace MedvedControl
{
    internal enum CloseAction { HideToTray, ConfirmExit, Exit }

    // Window policy only. Hiding must never stop device services or dispose the icon.
    internal static class DesktopLifetime
    {
        internal static CloseAction Decide(bool userClose, bool useTray, bool explicitExit, bool approved)
        {
            if (approved || !userClose) return CloseAction.Exit;
            if (useTray && !explicitExit) return CloseAction.HideToTray;
            return CloseAction.ConfirmExit;
        }
        internal const string ExitMessage = "После закрытия часть функций будет недоступна: настройка устройств и синхронизация с ПО.\n\nСохранённые Fn-привязки, макросы и подсветка продолжат работать. Часы и индикатор NUM на LCD будут скрыты.\n\nЗакрыть Центр управления?";
    }
}
