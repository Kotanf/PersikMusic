# Персик Музыка 10.0.1009.1 LTSC

Отдельный проект WPF для Windows x64 на .NET 11.

```powershell
dotnet build PersikMusic.slnx -c Release
dotnet test PersikMusic.Tests -c Release --no-build
dotnet run --project PersikMusic.csproj -c Release
dotnet publish PersikMusic.csproj -c Release -r win-x64
```

Запускайте `PersikMusic.exe` из распакованной папки. Для генератора музыки предусмотрен необязательный файл `Assets/metal.sf2`. Он хранится локально и не входит в Git.

## Облако

Для своего хранилища S3 клиент читает `Storage__Endpoint`, `Storage__Bucket`, необязательные `Storage__Region`, `Storage__AccessKey` и `Storage__SecretKey` из окружения пользователя. Применяйте доступ только на чтение и не добавляйте ключи в Git. Для публичного бакета можно указать `Storage__Anonymous=true`.
