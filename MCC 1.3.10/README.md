# МЕДВЕДЬ — Центр управления 1.3.10

Исходники выпуска от 7 декабря 2026 года для KD87A и NumPad (GAM и GMS).

- В `source/` находятся код приложения на C#, интерфейс HTML/CSS/JavaScript и сценарии сборки. Файл `app.html` создаётся из модулей интерфейса при сборке.
- В `source/gms_native_019/` и `source/num_boot_019/` находятся исходники служебных программ на Go.
- В `assets/store/` находятся исходники встроенных тем.

## Подготовка и сборка

Понадобятся Windows x64, Windows PowerShell 5.1, компилятор .NET Framework 4.x, Windows SDK 10.0.17763 или новее с файлом `UnionMetadata/.../Windows.winmd` и Python 3.10 или новее.

Для точного набора шрифтов, графики, служебных образов, модуля GMS и библиотек WebView2 используйте полный пакет обновления **1.3.10**. Укажите каталог, в котором лежат его `update.json`, EXE и `Resources/`. Выполните в Windows PowerShell из корня репозитория:

```powershell
.\prepare-release-assets.ps1 -ReleaseDir 'D:\Downloads\1.3.10'
.\source\build.ps1 -PrepareOnly
.\source\build.ps1 -ServerUpdate
```

Первая команда проверяет пакет и извлекает ресурсы локально. Вторая проверяет входные файлы. Третья создаёт релизное обновление в `server-update/`. Для обычной локальной сборки выполните `.\source\build.ps1`. Если Python доступен под другим именем, передайте путь параметром `-Python`.
