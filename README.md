# Persik Music

Нативный плеер Windows 11 на WinUI 3 и .NET 11. Он воспроизводит локальные файлы и музыку из S3, отображает вложенные папки облачного каталога и поддерживает избранное, плейлисты, «Мою волну» и системные медиаклавиши.

[Страница проекта](https://kotanf.github.io/PersikMusic/) · [Релизы Windows x64](https://github.com/Kotanf/PersikMusic/releases) · [Сборка и настройка](GETTING_STARTED.md)

На странице «Итоги года» доступны время прослушивания, количество треков, прослушиваний и активных дней, топы и график по месяцам. Данные хранятся на компьютере и могут быть выгружены в CSV.

```powershell
dotnet build PersikMusic.slnx -c Release
dotnet test PersikMusic.Tests -c Release --no-build
dotnet run --project PersikMusic.WinUI3
```
