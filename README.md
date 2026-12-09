# Практическая работа № 4. Тестирование SubscriptionService

SubscriptionService — веб-API на C# и ASP.NET Core (.NET 10) с SQLite. Он ведёт учёт подписок и оплат, рассчитывает расходы и защищает пользовательские данные с помощью JWT.

[Отчёт Word](docs/Report.docx) · [Матрица требований](docs/Requirements.md) · [Сводка с результатами повторного прогона](docs/results/run-summary.json)

| Этап | Результат |
|---|---|
| 1. Инспекция | Требования FR-01–FR-08 и NFR-01–NFR-02 сопоставлены с реализацией и сценариями. |
| 2. Публикация | Release-сборка проверена на IIS Express. Для приёмки настроен отдельный сайт полного IIS. [Скриншот](docs/screenshots/02-iis-express.png) |
| 3. Смоук | Postman — 8 из 8 проверок. Дополнительный прогон через PowerShell — 11 из 11. [Аналитика](docs/screenshots/postman-05-analytics.png) · [Запрет удаления](docs/screenshots/postman-08-conflict.png) |
| 4. Юнит-тесты | NUnit — 9 из 9. В AnalyticsService и PaymentScheduleService покрыто 40 из 40 строк и 22 из 22 ветвей. [Скриншот](docs/screenshots/04-unit-nunit-coverlet.png) |
| 5. Интеграционные тесты | 15 из 15. Использованы WebApplicationFactory, HttpClient и отдельная SQLite для каждого теста. [Скриншот](docs/screenshots/05-integration-nunit.png) |
| 6. Приёмка | 15 из 15 HTTP-кодов совпали на полном IIS. Оплата сохранилась после перезапуска пула приложений. [Скриншот](docs/screenshots/06-acceptance-iis.png) |
| 7. Мутационное тестирование | Stryker.NET обнаружил 32 из 32 запущенных мутаций в двух сервисах расчёта. [Скриншот](docs/screenshots/07-stryker.png) |

Два прогона вместе покрыли 97 из 97 строк и 29 из 30 ветвей в трёх файлах Services. Метрики всей веб-сборки из интеграционного прогона приведены в отчёте. Двухчасовой срок JWT подтверждён статической инспекцией кода.

## Повторный запуск

Требуется .NET SDK 10. Из корня репозитория запустить команды PowerShell:

```powershell
dotnet test SubscriptionService.slnx
dotnet test SubscriptionService.UnitTests/SubscriptionService.UnitTests.csproj --collect 'XPlat Code Coverage'
dotnet test SubscriptionService.IntegrationTests/SubscriptionService.IntegrationTests.csproj --collect 'XPlat Code Coverage'
```

Для локального запуска API создать временный ключ JWT:

```powershell
$jwtBytes = New-Object byte[] 48
$jwtRandom = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $jwtRandom.GetBytes($jwtBytes) } finally { $jwtRandom.Dispose() }
$env:Jwt__Key = [Convert]::ToBase64String($jwtBytes)
dotnet run --project SubscriptionService/SubscriptionService.csproj --launch-profile http
```

Локальный профиль HTTP отвечает на порту 5026. Для Stryker.NET восстановить инструмент из манифеста и запустить его из папки юнит-тестов:

```powershell
dotnet tool restore
Push-Location SubscriptionService.UnitTests
try {
    dotnet stryker --mutate '**/AnalyticsService.cs' --mutate '**/PaymentScheduleService.cs' --reporter html --reporter json
} finally { Pop-Location }
```

Для приёмки нужен полный IIS с ASP.NET Core Hosting Bundle для .NET 10. Сценарий приёмки создаёт локальный сайт на порту 5185 и тестовую SQLite. Его следует запускать в Windows PowerShell с правами администратора после публикации сборки:

```powershell
dotnet publish SubscriptionService/SubscriptionService.csproj -c Release -o publish/IIS
.\Invoke-Acceptance.ps1
```
