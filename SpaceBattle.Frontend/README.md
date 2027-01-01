# SpaceBattle Frontend

Арена и панель управления используют Vue 3 и Vite.

Для сборки установите зависимости и запустите команды из каталога `SpaceBattle.Frontend`.

```powershell
npm ci
npm run build
```

Vite записывает страницы и ресурсы в `SpaceBattle.Server/wwwroot`. После сборки запускайте сервер обычной командой `dotnet run --project SpaceBattle.Server` из корня репозитория. При изменении Vue-компонентов повторите сборку.
