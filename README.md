# Lily Market — Backend

Кампусный аукцион-маркетплейс для студентов: выставляй товары, делай ставки в реальном времени, получай уведомления прямо на телефоне.

## Запуск

**Требования:** .NET 8 SDK, SQL Server LocalDB (входит в Visual Studio).

```bash
# 1. Запустить бэкенд
cd LilyMarket.Api
dotnet restore
dotnet run
# Swagger UI: https://localhost:7089/swagger

# 2. Запустить тесты
cd ../LilyMarket.Tests
dotnet test
```

Строка подключения в `appsettings.json`:
```json
"Default": "Server=(localdb)\\mssqllocaldb;Database=LilyMarket;Trusted_Connection=True;"
```

---

## Архитектурное решение

Выбран **гибридный подход (Б): REST + SignalR**.

Команды (создание аукциона, подача ставки, отмена) передаются через REST-эндпоинты — это даёт стандартную HTTP-семантику, простоту тестирования и читаемые коды ошибок (400, 401, 403, 404). События реального времени (новая ставка, завершение аукциона, уведомления, счётчик зрителей) рассылаются через SignalR — это минимизирует задержку и исключает polling.

От чистого SignalR (вариант А) отказались, потому что тестирование Hub-методов сложнее, а стандартные HTTP-инструменты (Swagger, curl) не работают из коробки. От polling (вариант В) отказались как от неприемлемого для торгов в реальном времени — он расходует батарею и создаёт задержку между ставками. Гибрид даёт оптимальный баланс: REST упрощает разработку и тестирование, SignalR обеспечивает моментальные обновления.

Аутентификация единая для обоих каналов: JWT передаётся в заголовке `Authorization` для REST и в query string `?access_token=` для SignalR (через `OnMessageReceived` в `JwtBearerEvents`).

---

## API

### Аутентификация

| Метод | URL | Тело | Описание |
|---|---|---|---|
| POST | `/api/auth/register` | `{username, email, password}` | Регистрация |
| POST | `/api/auth/login` | `{email, password}` | Вход, возвращает JWT |
| GET | `/api/auth/me` | — (Bearer) | Текущий пользователь |

**Ответ login/register:**
```json
{
  "token": "<jwt>",
  "user": { "id": 1, "username": "alice", "email": "alice@uni.edu" }
}
```

---

### Аукционы

| Метод | URL | Auth | Описание |
|---|---|---|---|
| GET | `/api/auctions` | — | Список аукционов (с пагинацией) |
| GET | `/api/auctions/{id}` | — | Детальная страница лота |
| POST | `/api/auctions` | ✅ | Создать аукцион |
| PATCH | `/api/auctions/{id}` | ✅ | Редактировать (только до первой ставки) |
| DELETE | `/api/auctions/{id}` | ✅ | Отменить (только до первой ставки) |
| POST | `/api/auctions/{id}/confirm` | ✅ | Победитель подтверждает сделку |

**GET /api/auctions** — query-параметры:
- `sort` — `ending_soon` (по умолчанию) \| `newest` \| `price_asc` \| `price_desc` \| `most_bids`
- `category` — фильтр по категории
- `search` — полнотекстовый поиск по названию и описанию
- `page` — номер страницы (по умолчанию: 1)
- `pageSize` — размер страницы, максимум 50 (по умолчанию: 20)

**POST /api/auctions** — тело запроса:
```json
{
  "title": "MacBook Pro 2021",
  "description": "Продаю MacBook Pro M1, состояние отличное...",
  "category": "Tech",
  "condition": "Like New",
  "pickupLocation": "Главная библиотека, вход",
  "imageUrl": "https://localhost:7089/uploads/abc123.jpg",
  "startingBid": 500.00,
  "minimumIncrement": 25.00,
  "buyNowPrice": 1200.00,
  "endTime": "2026-12-31T18:00:00Z"
}
```

**GET /api/auctions/{id}** — возвращает дополнительно:
- `viewerCount` — сколько пользователей сейчас смотрят лот (из SignalR)
- `highestBidderUsername` — ник текущего лидера ставок
- `condition`, `pickupLocation` — состояние товара и место получения

---

### Ставки

| Метод | URL | Auth | Описание |
|---|---|---|---|
| GET | `/api/auctions/{id}/bids` | — | История ставок |
| POST | `/api/auctions/{id}/bids` | ✅ | Сделать ставку |

**POST /api/auctions/{id}/bids:**
```json
{ "amount": 550.00 }
```

**Возможные ошибки (400):**
- `"Auction is not active."` — аукцион не активен
- `"Auction has already ended."` — время истекло
- `"Sellers cannot bid on their own auctions."` — продавец не может ставить на свой лот
- `"Bid must be at least X.XX (current: Y.YY, increment: Z.ZZ)."` — ставка слишком мала

---

### Загрузка изображений

| Метод | URL | Auth | Описание |
|---|---|---|---|
| POST | `/api/uploads` | ✅ | Загрузить фото лота |

**POST /api/uploads** — multipart/form-data, поле `file`.  
Ограничения: максимум 5 МБ, форматы jpg/jpeg/png/webp/gif.

**Ответ:**
```json
{ "url": "https://localhost:7089/uploads/a9c551d6-da25-476e-b74c-06e95677d6f9.jpg" }
```

Полученный URL передаётся в поле `imageUrl` при создании аукциона.

---

### Уведомления

| Метод | URL | Auth | Описание |
|---|---|---|---|
| GET | `/api/notifications` | ✅ | Последние 50 уведомлений |
| POST | `/api/notifications/read-all` | ✅ | Отметить все как прочитанные |

---

## SignalR

**Hub URL:** `/hubs/auction?access_token=<jwt>`

### Методы клиента → сервер

| Метод | Параметры | Описание |
|---|---|---|
| `JoinAuction` | `auctionId: int` | Подписаться на обновления лота |
| `LeaveAuction` | `auctionId: int` | Отписаться |

После `JoinAuction` сервер немедленно отправляет `AuctionState` с актуальным состоянием — это позволяет клиенту синхронизироваться после переподключения без дополнительного REST-запроса.

### События сервер → клиент

**`AuctionState`** (только вызвавшему клиенту, после JoinAuction):
```json
{
  "auctionId": 42,
  "currentBid": 560.00,
  "bidCount": 5,
  "status": "Active",
  "endTime": "2026-12-31T18:00:00Z",
  "viewerCount": 3
}
```

**`BidPlaced`** (всем в комнате `auction-{id}`):
```json
{
  "auctionId": 42,
  "newCurrentBid": 560.00,
  "bidCount": 5,
  "latestBid": {
    "id": 17, "amount": 560.00, "placedAt": "...",
    "bidderId": 3, "bidderUsername": "bob"
  },
  "auctionClosed": false,
  "winnerUsername": null
}
```

**`AuctionEnded`** (всем в комнате):
```json
{ "auctionId": 42, "winnerId": 3, "finalBid": 560.00 }
```

**`AuctionCanceled`** (всем в комнате):
```json
{ "auctionId": 42 }
```

**`ViewerCountUpdated`** (всем в комнате):
```json
{ "auctionId": 42, "viewerCount": 4 }
```

**`Notification`** (личная группа `user-{id}`):
```json
{
  "id": 99, "type": "Outbid",
  "message": "You've been outbid on \"MacBook Pro 2021\". New highest bid: $560.00.",
  "auctionId": 42, "createdAt": "..."
}
```

Типы уведомлений: `BidAccepted`, `Outbid`, `Won`, `AuctionSold`, `AuctionEndedNoBids`, `EndingSoon`.

---

## Тесты

```bash
dotnet test
```

- **`BidValidatorTests`** — 12 unit-тестов валидатора ставок: валидная ставка, ниже инкремента, на завершённый аукцион, продавец на свой лот, buy-now, конкурентность двух одновременных ставок.
- **`AuctionLifecycleTests`** — интеграционные тесты на in-memory БД: завершение по времени, завершение без ставок, немедленное закрытие по buy-now, выбор победителя.
