# Персик Музыка 10.0.1009.1 LTSC

**Это устаревшая версия на WPF. Она будет получать обновления реже основной версии.** Ветка предназначена для пользователей, которым нужен прежний интерфейс.

[Перейти на новую версию для Windows 11](https://github.com/Kotanf/PersikMusic/releases/latest) · [Скачать LTSC](https://github.com/Kotanf/PersikMusic/releases/tag/v10.0.1009.1-ltsc)

Распакуйте ZIP в отдельную папку и запустите `PersikMusic.exe`. Системные требования и настройка облака описаны в [инструкции](GETTING_STARTED.md).

В этой версии Ctrl + F выделяет строку поиска, удержание пробела и M больше не переключает воспроизведение и звук многократно.

```powershell
dotnet build PersikMusic.slnx -c Release
dotnet test PersikMusic.Tests -c Release --no-build
dotnet run --project PersikMusic.csproj -c Release
```

Конфигурация в копии очищена от локальных ключей. Профиль Windows и сохранённые настройки плеера по-прежнему общие с основной версией. Не запускайте обе версии одновременно для изменения настроек. Сборку и тесты выполняйте в этом каталоге.

[Пользовательское соглашение для WinUI и сайта](https://kotanf.github.io/PersikMusic/agreement.html) · [Политика конфиденциальности, включая LTSC](https://kotanf.github.io/PersikMusic/privacy.html)
