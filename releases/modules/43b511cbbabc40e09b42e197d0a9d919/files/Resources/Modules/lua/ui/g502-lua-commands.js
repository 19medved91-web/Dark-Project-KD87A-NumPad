// Reference for the restricted API in native/g502-lua.c. All snippets are local text.
window.medvedG502LuaHelp=(()=>{
  'use strict';
  const keyArgs='От 1 до 32 клавиш. Используйте имена со схемы или скан-коды 1–511, кроме 256. У расширенных клавиш установлен бит 0x100.';
  const mouseArgs='От 1 до 32 номеров кнопок Windows. 1 — левая, 2 — средняя, 3 — правая, 4 — назад, 5 — вперёд.';
  const coords='x и y — целые числа от 0 до 65535. Начало в левом верхнем углу, конец в правом нижнем.';
  const commands=[
    ['PressKey(клавиша, …)','Нажимает клавиши и удерживает их до ReleaseKey.',keyArgs,'PressKey("lctrl")\nPressAndReleaseKey("c")\nReleaseKey("lctrl")'],
    ['ReleaseKey(клавиша, …)','Отпускает клавиши, нажатые сценарием.',keyArgs,'ReleaseKey("lctrl")'],
    ['PressAndReleaseKey(клавиша, …)','Нажимает клавиши в указанном порядке и отпускает в обратном.',keyArgs,'PressAndReleaseKey("lgui", "lshift", "s")'],
    ['IsModifierPressed(имя)','Возвращает true, если модификатор зажат.','Для любой стороны используйте shift, ctrl, alt. Для конкретной стороны — lshift, rshift, lctrl, rctrl, lalt, ralt, lgui или rgui. Последние два обозначают Win.','if IsModifierPressed("ctrl") then\n  OutputLogMessage("Ctrl нажат")\nend'],
    ['IsKeyLockOn(имя)','Проверяет состояние клавиши с фиксацией и возвращает true или false.','Принимает capslock, numlock или scrolllock.','local caps = IsKeyLockOn("capslock")'],
    ['EnablePrimaryMouseButtonEvents(включить)','Разрешает или отключает события левой кнопки мыши.','true или 1 — получать события, false или 0 — отключить. По умолчанию выключено. Для получения первого нажатия вызовите до определения OnEvent либо при активации профиля.','EnablePrimaryMouseButtonEvents(true)'],
    ['IsMouseButtonPressed(номер)','Возвращает true, пока кнопка мыши нажата.','Один номер кнопки Windows от 1 до 5. Для дополнительных G-кнопок проверяйте arg в OnEvent.','local held = IsMouseButtonPressed(2)'],
    ['PressMouseButton(номер, …)','Нажимает и удерживает кнопки мыши.',mouseArgs,'PressMouseButton(2)\nSleep(50)\nReleaseMouseButton(2)'],
    ['ReleaseMouseButton(номер, …)','Отпускает кнопки мыши, нажатые сценарием.',mouseArgs,'ReleaseMouseButton(2)'],
    ['PressAndReleaseMouseButton(номер, …)','Нажимает кнопки мыши и отпускает в обратном порядке.',mouseArgs,'PressAndReleaseMouseButton(2)'],
    ['GetMousePosition()','Возвращает две координаты курсора относительно основного экрана.','Без параметров. Значения x и y от 0 до 65535. За пределами основного экрана координаты ограничиваются его границами.','local x, y = GetMousePosition()\nOutputLogMessage("x = %d, y = %d", x, y)'],
    ['MoveMouseRelative(dx, dy)','Сдвигает курсор относительно текущего положения.','dx и dy от −65535 до 65535. Положительные значения сдвигают курсор вправо и вниз. Длина перемещения зависит от настроек Windows.','MoveMouseRelative(20, -10)'],
    ['MoveMouseTo(x, y)','Перемещает курсор в заданную точку основного экрана.',coords,'MoveMouseTo(32768, 32768)'],
    ['MoveMouseToVirtual(x, y)','Перемещает курсор по общему рабочему столу всех мониторов.',coords,'MoveMouseToVirtual(32768, 32768)'],
    ['MoveMouseWheel(шаги)','Прокручивает колесо мыши.','Целое число от −32767 до 32767. Положительное — вверх, отрицательное — вниз.','MoveMouseWheel(-1)'],
    ['LaunchProgram(идентификатор)','Запускает выбранную программу по нажатию или отпусканию клавиши либо кнопки мыши.','Выберите программу из списка или укажите EXE. Центр подставит её идентификатор. После переноса сценария на другой компьютер выберите программу заново.','LaunchProgram("идентификатор")'],
    ['PlayMacro(имя)','Запускает макрос из библиотеки Центра.','Укажите уникальное имя в кавычках, от 1 до 256 байт UTF-8. Замените «Мой макрос» на имя из своей библиотеки. Для однократного нажатия используйте режим «Без повтора» или «Переключатель».','PlayMacro("Мой макрос")'],
    ['AbortMacro()','Останавливает макросы, запущенные этим сценарием.','Без параметров. Сам сценарий продолжает работу.','AbortMacro()'],
    ['Sleep(мс)','Приостанавливает сценарий на заданное время.','Целое число от 0 до 1000 миллисекунд. Все паузы входят в общий лимит обработки события 1800 мс.','Sleep(100)'],
    ['GetRunningTime()','Возвращает время с запуска текущего экземпляра сценария.','Без параметров. Результат в миллисекундах.','local ms = GetRunningTime()\nOutputLogMessage("Прошло %d мс", ms)'],
    ['OutputLogMessage(формат, …)','Записывает сообщение в журнал Центра.','Строка формата и значения для подстановки. %s — строка, %d — целое число, %% — знак процента. Не более 8192 байт на сообщение.','OutputLogMessage("Событие %s", event)']
  ];
  // Both editors use these command descriptions, including keyboard-only installs.
  return {commands:Object.freeze(commands.map(row=>Object.freeze(row.slice())))};
})();
