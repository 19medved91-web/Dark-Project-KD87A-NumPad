[English](README.en.md)

# МЕДВЕДЬ — софт для Dark Project KD87A, HS5 v2, Logitech G502 и Thermalright Trofeo Vision

**МЕДВЕДЬ (MEDVED Control Center, MCC)** — программа для Windows, в которой можно настроить клавиатуру Dark Project KD87A с NumPad, мышь Logitech G502, гарнитуру Dark Project HS5 v2 и отдельный USB-экран Thermalright Trofeo Vision.

**[Скачать MCC.exe для Windows](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/download/MCC/MCC.exe)** · [Страница релиза](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/tag/MCC) · [Сайт проекта](https://mdd-soft.ru/) · [Тема на 4PDA](https://4pda.to/forum/index.php?showtopic=1127427)

https://github.com/user-attachments/assets/06f7aef7-cd88-446b-8afc-055c54835629

![Интерфейс Центра управления МЕДВЕДЬ в Windows](https://github.com/user-attachments/assets/06f7aef7-cd88-446b-8afc-055c54835629)

## Поддерживаемые устройства

### Клавиатура Дарк Проджект (Dark Project) KD87A + NumPad

Настройка подсветки, профилей, клавиш Fn и макросов. Для экрана клавиатуры есть часы, анимации и дополнительные темы. Подсветка клавиатуры и съёмного цифрового блока может работать вместе. Например, эффект «Капля» проходит через стык клавиатуры и NumPad независимо от того, с какой стороны подключён цифровой блок.

Альтернативная прошивка предназначена для **KD87A с дисплеем и съёмным NumPad**. Для ревизий **GAM** и **GMS** используются разные образы. Одного названия KD87A на коробке недостаточно: перед прошивкой проверьте полную модель и ревизию.

### Мышь Logitech G502

Настройка кнопок мыши Logitech G502 и второго слоя команд через G-Shift. Доступные функции зависят от версии мыши и способа подключения. Поддержку одной версии G502 не стоит считать подтверждением для всей линейки.

### Гарнитура Dark Project HS5 v2

Настройка звучания наушников и микрофона в Центре управления. HS5 v2 — отдельное устройство, прошивка KD87A к нему не относится.

### USB-экран Thermalright Trofeo Vision LCD 6,86″

Настройка отдельной панели **Trofeo Vision LCD 6,86″ (1280 × 480)**: часы, системные показатели и визуализация музыки. Перед включением экрана в MCC закройте TRCC. Этот раздел относится к отдельному USB-экрану, а не ко всей линейке Trofeo Vision.

## Установка программы

1. Скачайте и запустите [веб-установщик MCC.exe](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/releases/download/MCC/MCC.exe). Для установки нужен интернет.
2. Подключите устройство и откройте его раздел в Центре управления.
3. Если переходите с заводской прошивки KD87A на МЕДВЕДЬ, сначала прочитайте [инструкцию со скриншотами](INSTALL.md). **Не запускайте полную очистку, пока не проверили модель и ревизию.** При обычном обновлении МЕДВЕДЬ полная очистка не нужна.

## Как это сделано

Центр управления работает как приложение Windows на C# и WinForms. Интерфейс на HTML, CSS и JavaScript открывается внутри WebView2, а обмен с клавиатурой идёт через USB HID. О том, с чего начался проект и как устроена работа с KD87A и NumPad, я рассказал [в статье на Хабре](https://habr.com/ru/articles/1118594/).

## Вопросы и поддержка

Обсуждение и вопросы — в [теме проекта на 4PDA](https://4pda.to/forum/index.php?showtopic=1127427). Об ошибке можно сообщить и в [GitHub Issues](https://github.com/19medved91-web/Dark-Project-KD87A-NumPad/issues).

Чтобы было проще разобраться, укажите точную модель устройства, версию MCC, версию Windows и шаги, после которых появляется проблема. Для KD87A и NumPad укажите также ревизию и версию прошивки.

## Лицензия

[Публичная лицензия МЕДВЕДЬ](LICENSE)

По вопросам коммерческого лицензирования: [uroltar@ya.ru](mailto:uroltar@ya.ru).

<details>
<summary>Все скриншоты вер. 1.6.x</summary>
<img width="1568" height="973" alt="Снимок экрана 2026-12-14 003152" src="  https://github.com/user-attachments/assets/06f7aef7-cd88-446b-8afc-055c54835629" />
<img width="1566" height="974" alt="Снимок экрана 2026-12-14 003152" src="https://github.com/user-attachments/assets/e9b9c24f-fde1-48c4-98d2-05b5de973979" />
<img width="1579" height="973" alt="Снимок экрана 2026-12-14 003209" src="https://github.com/user-attachments/assets/271f2b05-ecff-4e48-892a-edeeaa30a536" />
<img width="1580" height="981" alt="Снимок экрана 2026-12-14 000921" src="https://github.com/user-attachments/assets/69817e4e-d511-4d8e-aeae-255c01754058" />
<img width="1576" height="978" alt="Снимок экрана 2026-12-14 003223" src="https://github.com/user-attachments/assets/fedb4dcf-7e60-41a4-a06a-d5ee2de66073" />
<img width="1582" height="980" alt="Снимок экрана 2026-12-14 000926" src="https://github.com/user-attachments/assets/22f399c8-e9da-49b3-9582-dd3d5f755cbe" />
<img width="1568" height="976" alt="Снимок экрана 2026-12-14 003234" src="https://github.com/user-attachments/assets/5f8ddbbc-109a-4e24-ba32-ba2c954dbab1" />


</details>


<details>
<summary>📜 Скриншоты старых версий MCC (версия 0.3.201)</summary>

<p><em>Эти скриншоты относятся к устаревшей версии.</em></p>

<img width="1200" alt="Главный экран, версия 03.201" src="https://github.com/user-attachments/assets/045e95c3-6357-4d1f-8301-9b77ebbb9144" />

<img width="1200" alt="Настройки подсветки, версия 03.201" src="https://github.com/user-attachments/assets/90992f04-728b-46ba-86f5-510cbef2b99a" />

<img width="2559" height="1385" alt="image" src="https://github.com/user-attachments/assets/8cb2e0bf-8f39-47af-b5e2-4d4f411f7148" />

<img width="2559" height="1389" alt="image" src="https://github.com/user-attachments/assets/2957c0ca-43fc-4775-a9d0-05c21c46b622" />

<img width="2559" height="1389" alt="image" src="https://github.com/user-attachments/assets/0d4eea2c-c7f1-42a0-8bda-69d328134d13" />

<img width="2559" height="1388" alt="image" src="https://github.com/user-attachments/assets/4459a419-b94b-4e2b-8187-9cfa98326090" />

<img width="2555" height="1386" alt="image" src="https://github.com/user-attachments/assets/9a7b3afb-9e75-4489-8be8-78f3aa3f4ab8" />

<img width="2559" height="1392" alt="image" src="https://github.com/user-attachments/assets/dd3b8f10-33e2-4499-9c68-c33085089ac2" />

<img width="2559" height="1385" alt="image" src="https://github.com/user-attachments/assets/b1545f85-357a-48c3-8658-74b70820f73d" />

</details></summary>

<details>
<summary>📜 Скриншоты старых версий MCC (версия 1.3.10)</summary>
<p><em>Эти скриншоты относятся к устаревшей версии 1.3.10.</em></p>

<img width="1200" alt="Главный экран, версия 1.3.10" src="https://github.com/user-attachments/assets/47e40368-a092-4b7d-ab10-afadac5cb7e4" />
<img width="2556" height="1385" alt="Снимок экрана 2026-12-07 142215" src="https://github.com/user-attachments/assets/1d4a0117-5c78-4f2c-adb8-4bab21a27bc9" />
<img width="2559" height="1386" alt="Снимок экрана 2026-12-07 142154" src="https://github.com/user-attachments/assets/5deb9af7-8a33-4ad1-a2fd-623ce42da58e" />
<img width="2559" height="1384" alt="Снимок экрана 2026-12-07 142145" src="https://github.com/user-attachments/assets/880779a9-2ce0-4e1e-8232-7817ca7c48e0" />
<img width="2559" height="1385" alt="Снимок экрана 2026-12-07 142114" src="https://github.com/user-attachments/assets/bbf1ee92-c3ff-4fa4-a107-3a111763223b" />
<img width="2557" height="1387" alt="Снимок экрана 2026-12-07 142102" src="https://github.com/user-attachments/assets/ad38224b-dab0-4b2f-aebe-f0eb84d4401a" />
<img width="2559" height="1389" alt="Снимок экрана 2026-12-07 142055" src="https://github.com/user-attachments/assets/ec194908-e41f-4902-b700-2d3f38a0c339" />
<img width="2554" height="1387" alt="Снимок экрана 2026-12-07 142049" src="https://github.com/user-attachments/assets/2b03bfb0-fe01-48a5-8189-ecf64f0df989" />
</details></summary>
