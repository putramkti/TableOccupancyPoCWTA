# LunchSpot

**Product Requirements Document — MVP**

**Team**: Putra Jadi Mukti · Fasya Raihan Maulana · Zulfa Fatah Akbar Ahmad

- **System name**: LunchSpot.
- **What it does**: It watches a canteen with a camera and tells people on their phone whether it's full or has room, in real time.
- **The problem it fixes**: Right now you walk over to a packed canteen, see there's no seat, and walk back. You can't tell it's full until you're standing in it, and during a short break that wasted trip stings.
- **Hard constraints**: Three developers, one gaming laptop for inference (RTX 3060, ~6 GB VRAM, Ryzen 7, 16 GB RAM), and a deadline of end of July 2026. That gives us roughly three weeks. The backend is ASP.NET with Clean Architecture, the Repository Pattern, and dependency injection. We train no custom model. We try the pure-.NET vision path first (YoloDotNet on ONNX Runtime with CUDA) and keep a Python microservice ready as a fallback.
- **Assumptions I made so the design stays concrete**: The inference process runs on its own and proves who it is to the backend with a per-camera API key. PostgreSQL holds the source of truth. The MVP client is a read-only web dashboard that anyone can open. User accounts, mobile push, and the "a seat just opened" alert are stretch goals. Change any of these and the rest of the doc shifts with it.

---

## 1. Objective

**What the system has to do, as a plain checklist:**

- [x] Pull frames from one or more canteen cameras (a webcam or an RTSP stream), slowly. Roughly one frame every three seconds. This is not live video.
- [x] Find the people inside a marked region of interest (a zone you draw once per camera) using a YOLO model that already ships trained on COCO, and count them.
- [x] Turn a smoothed head-count into a per-canteen status of _available_ or _full_, using a threshold you set for that canteen.
- [x] Store the readings over time and expose them so the client can draw a busy-hours chart.
- [x] Push the current status to connected clients within a second or two of a change.
- [x] Serve a client that shows each canteen's current status and its recent history.

**And the lines we're not crossing for the MVP, so scope stays honest:**

- **No per-seat detection.** We count people in a zone. We do not try to tell an empty chair from an occupied one yet.
- **No custom training.** We use the pretrained COCO `person` class and nothing hand-labelled.
- **No raw video leaves the inference process.** Frames get processed in memory and thrown away. Only the aggregate count travels anywhere.
- **No YOLOv12.** Its training runs are shaky and it eats more memory for no gain here.
- **No high frame rates.** Occupancy moves slowly, so a few seconds between frames is a design choice, not a compromise.

---

## 2. High-Level Architecture

**The dataflow, top to bottom:**

```text
RTSP / Webcam frame (one frame ~every 3s)
+--------------+        ---------------------------->        +---------------------------+
| Camera(s)    |                                             | Inference Service         |
| webcam/RTSP  |                                             | YoloDotNet + ORT (CUDA)   |
+--------------+                                             | fallback: Python/FastAPI  |
                                                             | count in ROI -> smooth    |
                                                             +------------+--------------+
                                                                          | POST /v1/readings
                                                                          | X-Api-Key: lsk_live_***
                                                                          v
+--------------+        GET /v1/... (REST, read-only)        +---------------------------+
| Web client   | <-----------------------------------------> | ASP.NET Backend           |
| dashboard    |        SignalR /hubs/occupancy (WS)         | API / App / Domain / Inf  |
+--------------+              live status push               +------------+--------------+
                                                                          | EF Core
                                                                          v
                                                             +---------------------------+
                                                             | PostgreSQL                |
                                                             | canteens, cameras,        |
                                                             | readings, current status  |
                                                             +---------------------------+
```

### Inference Service (`LunchSpot.Inference`, its own process)

- Holds the camera connection, grabs frames on a timer, runs YOLO, counts the people inside the zone, and smooths the number over the last few cycles.
- Sends one reading per camera each cycle over authenticated HTTP.
- Writes nothing to disk. The only thing it remembers is the smoothing window, and that lives in memory.
- It does not own the threshold logic and it never talks to the database or the client.

### ASP.NET Backend (`LunchSpot.Api`, Clean Architecture)

- Checks the API key on every reading, then stores the reading through a repository.
- Keeps each canteen's current status and watches for the moment it flips.
- Serves the REST endpoints and runs the SignalR hub that pushes live status.
- It runs no inference, holds no camera, and touches no video.

### PostgreSQL

- The source of truth for canteens, cameras, readings, and current status.
- It stores what the backend hands it. It computes no occupancy of its own.

### Web client

- A read-only dashboard: current status per canteen plus a recent-history chart. It listens on SignalR for live updates.
- No login in the MVP, and it never receives an image.

---

## 3. Authentication & Token Strategy

There are two trust boundaries. Only the first one ships now; the second is sketched for the stretch scope.

### Credential: a per-camera API key

I picked a static key over a JWT because the inference process is a machine you own, running for days on your own hardware. It wants one stable credential, not a short user token it has to keep refreshing. Rotating a single key per camera beats standing up an auth server in a three-week build.

- **Format**: `lsk_live_` followed by 24 random bytes in Base62, for example `lsk_live_7hK2pQ9mXvR4tB8sN1wD6zLc`. The prefix makes a leaked key easy to grep for and easy for a secret scanner to flag.
- **Header**: `X-Api-Key: lsk_live_7hK2pQ9mXvR4tB8sN1wD6zLc`

**How it's minted, when you register a camera:**

1. The backend draws 24 random bytes, Base62-encodes them with the prefix, and now holds the raw key.
2. It hashes that with SHA-256 and saves only the hex hash in `cameras.api_key_hash`.
3. It returns the raw key once, in that one response. After that the raw key is gone from the server.
4. You paste the raw key into the inference service's config.

**What we keep**: the hash and the last-rotated timestamp.
**What we never keep or log**: the raw key.
**Why plain SHA-256 and not bcrypt here?** An API key is already long and random, so a fast hash with a constant-time compare is enough and saves us a slow hash on every request. Passwords in 3.2 are different, and they get Argon2id.

```csharp
// Generation
string raw = "lsk_live_" + Base62.Encode(RandomNumberGenerator.GetBytes(24)); // shown ONCE
string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
// persist: hash + DateTime.UtcNow ; return: raw

// Verification (every /v1/readings request)
string presented = ctx.Request.Headers["X-Api-Key"];
byte[] presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
byte[] storedHash = Convert.FromHexString(camera.ApiKeyHash);
bool valid = CryptographicOperations.FixedTimeEquals(presentedHash, storedHash);
```

### Credential: a short-lived JWT (STRETCH)

A short-lived JWT (about 15 minutes), handed out at login. It exists only to tie a user to their alert subscriptions. The anonymous dashboard needs no token at all.

- **Format**: a standard HS256 JWT with claims `{ sub, email, iat, exp }`.
- **Header**: `Authorization: Bearer <jwt>`.
- Passwords are hashed with Argon2id and never stored or logged in the clear.

---

## 4. Provisioning Flow

### 4.1 Register a canteen

`POST /v1/canteens`
Host: `api.lunchspot.local`
Content-Type: `application/json`

**Request:**

```json
{
  "name": "Main Hall Canteen",
  "capacity_threshold": 40
}
```

**Response `201 Created`:**

```json
{
  "id": "cant_01J8ZQ",
  "name": "Main Hall Canteen",
  "capacity_threshold": 40,
  "created_at": "2026-07-08T02:14:05Z"
}
```

_`capacity_threshold` is the smoothed head-count at or above which the canteen reads full. You tune it per canteen after you've watched some real footage._

### 4.2 Register a camera and mint its key

`POST /v1/canteens/cant_01J8ZQ/cameras`
Host: `api.lunchspot.local`
Content-Type: `application/json`

**Request:**

```json
{
  "name": "Main Hall - North Cam",
  "source_type": "rtsp",
  "source_uri": "rtsp://cam-user:REDACTED@10.20.0.11:554/stream1",
  "sample_interval_seconds": 3,
  "roi_polygons": [
    {
      "table_id": "table_1",
      "name": "meja makan",
      "points": [
        { "x": 374, "y": 375 },
        { "x": 538, "y": 372 },
        { "x": 562, "y": 420 },
        { "x": 373, "y": 425 },
        { "x": 374, "y": 375 }
      ]
    }
  ]
}
```

**Response `201 Created`:**

```json
{
  "id": "cam_01J8ZR",
  "canteen_id": "cant_01J8ZQ",
  "name": "Main Hall - North Cam",
  "source_type": "rtsp",
  "sample_interval_seconds": 3,
  "roi_polygons": [
    {
      "table_id": "table_1",
      "name": "meja makan",
      "points": [
        { "x": 374, "y": 375 },
        { "x": 538, "y": 372 },
        { "x": 562, "y": 420 },
        { "x": 373, "y": 425 },
        { "x": 374, "y": 375 }
      ]
    }
  ],
  "api_key": "lsk_live_7hK2pQ9mXvR4tB8sN1wD6zLc",
  "created_at": "2026-07-08T02:16:41Z"
}
```

_`api_key` shows up once and never again. Lose it and you rotate (section 10). The `source_uri` gets stored so the service can connect, but no read endpoint ever hands it back. For a webcam, send `"source_type": "webcam"` and `"source_uri": "0"` (the device index)._

---

## 5. Data Models / Schema

### `Canteen`

| Field                  | Type        | Attributes | Description                                |
| :--------------------- | :---------- | :--------- | :----------------------------------------- |
| **id**                 | text        | PK         | ULID with a `cant_` prefix                 |
| **name**               | text        | not null   |                                            |
| **capacity_threshold** | int         | not null   | smoothed count at or above this reads full |
| **created_at**         | timestamptz |            | UTC                                        |
| **updated_at**         | timestamptz |            | UTC                                        |

- **Constraints**: `Canteen.name` is unique.

### `Camera`

| Field                       | Type           | Attributes   | Description                                       |
| :-------------------------- | :------------- | :----------- | :------------------------------------------------ |
| **id**                      | text           | PK           | `cam_` prefix                                     |
| **canteen_id**              | text           | FK, not null | FK to `Canteen.id`                                |
| **name**                    | text           | not null     |                                                   |
| **source_type**             | enum           | not null     | `webcam` \| `rtsp`                                |
| **source_uri**              | text           | not null     | device index or RTSP URL. Secret, never returned. |
| **roi_polygons**            | CanteenTable[] | not null     | a list of CanteenTable, lazy loaded               |
| **sample_interval_seconds** | int            | not null     | default 3                                         |
| **api_key_hash**            | text           | not null     | SHA-256 hex                                       |
| **api_key_last_rotated_at** | timestamptz    | not null     |                                                   |
| **is_active**               | bool           | not null     | default true                                      |
| **last_reading_at**         | timestamptz    | nullable     | drives staleness                                  |
| **created_at**              | timestamptz    |              |                                                   |

- **Constraints**: `Camera.api_key_hash` is unique. Index on `Camera.canteen_id`.

### `OccupancyReading`

| Field               | Type        | Attributes   | Description                               |
| :------------------ | :---------- | :----------- | :---------------------------------------- |
| **id**              | bigserial   | PK           |                                           |
| **camera_id**       | text        | FK, not null | FK to `Camera.id`                         |
| **canteen_id**      | text        | FK, not null | denormalized so history queries stay fast |
| **person_count**    | int         | not null     | the smoothed value                        |
| **status**          | enum        | not null     | `available` \| `full`                     |
| **captured_at**     | timestamptz | not null     | when the inference cycle ran, in UTC      |
| **created_at**      | timestamptz | not null     | default `now`                             |
| **idempotency_key** | text        | not null     | `camera_id` + ':' + `captured_at`         |

- **Constraints**: `OccupancyReading.idempotency_key` is unique. Index on `(canteen_id, captured_at)` and `(camera_id, captured_at)`.

### `CanteenStatus` (one row per canteen, the current-state projection)

| Field            | Type        | Attributes | Description                        |
| :--------------- | :---------- | :--------- | :--------------------------------- |
| **canteen_id**   | text        | PK, FK     | FK to `Canteen.id`                 |
| **status**       | enum        | not null   | `available` \| `full` \| `unknown` |
| **person_count** | int         | not null   |                                    |
| **updated_at**   | timestamptz | not null   | UTC                                |

- **Constraints**: status is `unknown` when no fresh reading arrived inside the staleness window (default 30s).

### `CanteenTable` (canteen table)

| Field                  | Type        | Attributes | Description                            |
| :--------------------- | :---------- | :--------- | :------------------------------------- |
| **id**                 | text        | PK         |                                        |
| **canteen_id**         | text        | FK         | FK to `Canteen.id`                     |
| **status**             | enum        | not null   | `available` \| `occupied` \| `unknown` |
| **point**              | jsonb       | not null   | image point (x, y)                     |
| **Interface_position** | jsonb       | nullable   |                                        |
| **n_sided_polygon**    | int         | nullable   |                                        |
| **container_area**     | jsonb       | nullable   |                                        |
| **updated_at**         | timestamptz | not null   | UTC                                    |

### `User` (STRETCH)

| Field             | Type        | Attributes       | Description   |
| :---------------- | :---------- | :--------------- | :------------ |
| **id**            | text        | PK               | `usr_` prefix |
| **email**         | text        | unique, not null |               |
| **password_hash** | text        |                  | Argon2id      |
| **created_at**    | timestamptz |                  |               |

---

## 6. API Contracts

Every endpoint lives on `api.lunchspot.local`. Bodies are JSON. Timestamps are UTC ISO 8601.

### 6.1 Submit occupancy reading (inference to backend)

`POST /v1/readings`
**Headers:**
`X-Api-Key: lsk_live_7hK2pQ9mXvR4tB8sN1wD6zLc`
`Content-Type: application/json`

**Request:**

```json
{
  "captured_at": "2026-07-14T04:32:15Z",
  "person_count": 43,
  "raw_count": 45,
  "frame_confidence": 0.71
}
```

**Response `202 Accepted`:**

```json
{
  "canteen_id": "1",
  "status": "full",
  "person_count": 43,
  "recorded_at": "2026-07-14T04:32:15Z"
}
```

_`person_count` is the smoothed value the backend stores. `raw_count` and `frame_confidence` are optional diagnostics. The camera's identity comes from the key, not the body._

### 6.2 Get current status (client to backend)

`GET /v1/canteens/cant_01J8ZQ/status`

**Response `200 OK`:**

```json
{
  "canteen_id": "cant_01J8ZQ",
  "name": "Main Hall Canteen",
  "status": "full",
  "person_count": 43,
  "capacity_threshold": 40,
  "updated_at": "2026-07-14T04:32:15Z",
  "is_stale": false
}
```

### 6.3 List all canteens with current status

`GET /v1/canteens`

**Response `200 OK`:**

```json
[
  {
    "canteen_id": "cant_01J8ZQ",
    "name": "Main Hall Canteen",
    "status": "full",
    "person_count": 43,
    "updated_at": "2026-07-14T04:32:15Z",
    "is_stale": false,
    "available_table": 2,
    "total_table": 10,
    "status": "Full"
  },
  {
    "canteen_id": "cant_01J8ZS",
    "name": "East Wing Canteen",
    "status": "available",
    "person_count": 12,
    "updated_at": "2026-07-14T04:32:11Z",
    "is_stale": false,
    "available_table": 0,
    "total_table": 11,
    "status": "Available"
  }
]
```

### 6.4 Get occupancy history

`GET /v1/canteens/cant_01J8ZQ/history?from=2026-07-14T00:00:00Z&to=2026-07-14T23:59:59Z&bucket=15m`

**Response `200 OK`:**

```json
{
  "canteen_id": "cant_01J8ZQ",
  "bucket": "15m",
  "points": [
    { "t": "2026-07-14T04:00:00Z", "avg_count": 18, "peak_count": 27 },
    { "t": "2026-07-14T04:15:00Z", "avg_count": 31, "peak_count": 39 },
    { "t": "2026-07-14T04:30:00Z", "avg_count": 42, "peak_count": 48 }
  ]
}
```

### 6.5 SignalR hub (live push)

`WS /hubs/occupancy`
**Client invokes**: `SubscribeCanteen("cant_01J8ZQ")`
**Server pushes**: `"StatusChanged"`

**Pushed whenever the status or count changes:**

```json
{
  "canteen_id": "cant_01J8ZQ",
  "status": "available",
  "person_count": 29,
  "updated_at": "2026-07-14T05:10:02Z"
}
```

### 6.6 Provisioning endpoints

See 4.1, 4.2, and rotation in section 10.

### 6.7 Auth endpoints (STRETCH)

- `POST /v1/auth/register` -> `201`, body `{ email, password }`
- `POST /v1/auth/login` -> `200`, body `{ email, password }` -> `{ access_token, expires_in }`
- `POST /v1/subscriptions` -> `201`, Bearer JWT, body `{ canteen_id }`

---

## 7. Error Handling Rules

### Inference to Backend (`POST /v1/readings`)

- **`202 Accepted`**: Reading valid and stored (or a duplicate, see below).
- **`202 Accepted`**: Duplicate `idempotency_key` (same `camera_id` + `captured_at`): already received, not an error. No second insert.
- **`400 Bad Request`**: Malformed JSON, missing `captured_at`, or `person_count` < 0.
- **`401 Unauthorized`**: Missing/invalid/rotated key. Constant-time compare, generic message.
- **`403 Forbidden`**: Key valid but camera `is_active` = false.
- **`422 Unprocessable`**: `captured_at` is more than 60s in the future.
- **`503 Service Unavail`**: Database down. The inference service retries (see 8.4).

_The one that trips people up: a duplicate returns `202`, not `409`. So a retrying inference client that already got its reading through never sees a hard error for data the backend has._

### Client to Backend (REST reads)

- **`200 OK`**: Status or history returned.
- **`200 OK`**: Canteen exists but has no fresh reading -> status "unknown", `is_stale` true.
- **`404 Not Found`**: Unknown `canteen_id`.
- **`400 Bad Request`**: `from > to`, or an unsupported bucket value.

### Client to Backend (SignalR)

- Refused if the origin isn't allowed (CORS).
- On reconnect the client re-invokes `SubscribeCanteen`; the server replays current status once.

### Provisioning / rotation

- **`201 Created`**: Canteen or camera created; raw key returned once.
- **`409 Conflict`**: Canteen name already exists.
- **`404 Not Found`**: Rotating a key for a camera that doesn't exist.

---

## 8. End-to-End Runtime Flows

### 8.1 Initial setup

1. You `POST /v1/canteens`, get `cant_01J8ZQ`, and set its threshold.
2. You `POST` the camera with its source URI and ROI, and the response hands you the raw key once.
3. You drop the key, source URI, ROI, and interval into the inference service's config.
4. The service starts, opens the camera, and begins its loop.

### 8.2 Happy path (each cycle, about every 3s)

1. The service grabs one frame.
2. It runs YOLO for the `person` class, keeps the boxes whose centre sits inside the ROI and clears a confidence floor (say 0.35).
3. It updates the smoothing window and gets a smoothed `person_count`.
4. It sets the status to full when the smoothed count clears the threshold, otherwise available.
5. It `POST`s the reading with the timestamp and count.
6. The backend checks the key, stores the reading through the repository, updates `CanteenStatus`, and stamps the camera's `last_reading_at`.
7. If the status or count moved, the backend pushes `StatusChanged` over SignalR.
8. The client redraws that canteen's tile, and the reading also feeds the history chart.

### 8.3 Alert transition (STRETCH)

1. The backend spots a canteen going `full` -> `available`.
2. It looks up who subscribed to that canteen.
3. It sends each of them a notification (SignalR on web, push on mobile).
4. It debounces, so a canteen hovering at the boundary doesn't spam anyone. The alert fires only after the status holds available for a few cycles.

### 8.4 Failure and recovery

- **Backend or database down**: The inference service buffers readings in a small in-memory queue (cap about 200, drop the oldest when it fills, since stale occupancy helps no one) and retries with exponential backoff (1s, 2s, 4s, up to 30s). When the backend comes back, the service flushes. Because the idempotency key catches any reading it POSTs twice as a 202, nothing lands twice.
- **Camera drops**: The service reconnects on a backoff and stops sending readings meanwhile. Once `last_reading_at` ages past the staleness window (30s by default), the backend flips that canteen to `unknown` and pushes it, so the dashboard says "status unavailable" instead of showing a stale number.
- **CUDA won't load**: The service falls back to CPU inference (still fine at one frame every few seconds), or the team flips over to the Python microservice. Either way the backend contract doesn't change.

---

## 9. Security Requirements

Passwords (stretch) use Argon2id. JWTs stay short (about 15 min) and support refresh.

---

## 10. Credential Rotation API

### 10.1 Rotate a camera's API key (MVP)

`POST /v1/cameras/cam_01J8ZR/rotate-key`
Host: `api.lunchspot.local`
Content-Type: `application/json`

**Request:**

```json
{ "reason": "suspected leak in inference host config" }
```

**Response `200 OK`:**

```json
{
  "camera_id": "cam_01J8ZR",
  "api_key": "lsk_live_2FyC8nR5wK1mB7xP3aQ9dLtZ",
  "api_key_last_rotated_at": "2026-07-20T09:00:00Z"
}
```

_It makes a new raw key, overwrites the hash, stamps the rotation time, and kills the old key on the spot. The new key shows once. Until you reconfigure the inference service with it, that service's POSTs come back 401. Rotating a camera that doesn't exist returns 404._

### 10.2 Rotate a user token (STRETCH)

`POST /v1/auth/refresh`
Header: `Authorization: Bearer <refresh_token>`
-> `200` `{ "access_token": "<new_jwt>", "expires_in": 900 }`

---

## 11. Developer Implementation Checklist

### Inference Service (`LunchSpot.Inference`)

- [ ] Get YoloDotNet on ONNX Runtime + CUDA loading a YOLO11 model on the RTX 3060. Time-box this to two days; if it fights back, drop to CPU or the Python service.
- [ ] Export `yolo11n.pt` to `yolo11n.onnx`, and keep `yolo11s.onnx` ready in case recall is weak.
- [ ] Frame-grab loop for both webcam (device index) and RTSP, one frame per interval, resilient to reconnects.
- [ ] Keep only `person` detections inside the ROI above the confidence floor.
- [ ] Temporal smoothing (moving average or debounce over N cycles) producing `person_count`.
- [ ] Bounded retry queue with exponential backoff. Build `idempotency_key` as `camera_id:captured_at` in UTC.
- [ ] Load config (key, source URI, ROI, interval) from env or a secret file. Never log secrets.

### Backend, Domain and Application

- [ ] Entities: `Canteen`, `Camera`, `OccupancyReading`, `CanteenStatus` (plus `User` and `AlertSubscription` for stretch).
- [ ] The occupancy rule (`count >= threshold -> full`) as a pure function with unit tests.
- [ ] Repository interfaces (`ICanteenRepository`, `ICameraRepository`, `IOccupancyRepository`). YOLO is never named in here.
- [ ] The staleness rule that produces `unknown`.

### Backend, Infrastructure

- [ ] EF Core + PostgreSQL. Migrations for every table, constraint, and index from section 5.
- [ ] Repository implementations, with an idempotent insert that respects the unique `idempotency_key`.
- [ ] The API-key helper: SHA-256 plus a constant-time compare.

### Backend, API

- [ ] `POST /v1/readings` behind the API-key middleware, with validation and the section 7 status codes.
- [ ] `GET /v1/canteens`, `/v1/canteens/{id}/status`, and `/v1/canteens/{id}/history` with bucketing.
- [ ] Provisioning and rotation endpoints.
- [ ] The SignalR hub `/hubs/occupancy` with `SubscribeCanteen` and `StatusChanged`, wired through `IHubContext`.
- [ ] Rate limiting on `/v1/readings`, the CORS policy, and HTTPS enforcement.

### Client (web dashboard)

- [ ] Canteen list with live tiles, colour-coded for `full`, `available`, and `unknown`.
- [ ] A history chart for busy hours from `/history`.
- [ ] SignalR connection with auto-reconnect and re-subscribe.

### Quality

- [ ] Static analysis in the build, warnings driven toward zero.
- [ ] Unit tests over the domain rules and the application services, with the repositories and the reading source mocked, to hit the coverage goal.

---

## 12. Acceptance Criteria

- [ ] A camera posts readings, and `GET /v1/canteens/{id}/status` shows the latest smoothed count and the right status within 3s.
- [ ] A reading with a valid key returns `202`; a missing, invalid, or rotated key returns `401`, and the response never hints that a key almost matched.
- [ ] Re-posting a reading with a seen `idempotency_key` returns `202` and adds no second row (check the row count).
- [ ] `count >= threshold` reads full and below it reads available, proven by a unit test on the boundary values.
- [ ] No reading inside the staleness window flips the canteen to `unknown` with `is_stale` true.
- [ ] A status change lands as a `StatusChanged` event on a subscribed client with no manual refresh.
- [ ] `history?bucket=15m` returns non-overlapping 15-minute buckets, each with `avg_count` and `peak_count`.
- [ ] Rotating a key returns the new key once, and the old key returns `401` on the next reading.
- [ ] No raw key, RTSP credential, or JWT shows up in the logs during an end-to-end run.
- [ ] Stop the backend for 60s, restart it, and the buffered readings flush exactly once, no gaps beyond the buffer cap and no duplicates.
- [ ] Every API timestamp is UTC ISO 8601 with a `Z`.
- [ ] The inference service runs a full demo on the RTX 3060 at the set interval and survives an RTSP reconnect without crashing.

---

## 13. Final Design Decisions

**In plain terms**: LunchSpot counts the people in a zone with a pretrained YOLO11 COCO model, uses the `person` class only, no training, smooths the count over a few cycles, and calls the canteen full or available against a threshold you set per canteen. The inference service runs on its own and proves itself to the backend with a per-camera API key that's hashed at rest, shown once, and rotatable. The ASP.NET backend and PostgreSQL hold the source of truth for config, history, and current status. The backend pushes live updates over SignalR and serves a read-only web dashboard. Raw video never leaves inference. The vision runtime hides behind an interface, so YoloDotNet with CUDA is the main path and a Python or FastAPI microservice is the backup, with the same backend contract either way.

### Who owns which source of truth

- Config, occupancy history, and current status live in PostgreSQL, behind the backend.
- The live smoothing window lives in the inference service, in memory, and vanishes on restart.
- The occupancy meaning (threshold, staleness) lives in the backend's domain layer.

### Three tracks the team can run in parallel

- **Track A, vision and inference** (one owner, highest risk):
  - **Days 1 to 2**: get CUDA working on the RTX 3060 or fall back, then run YOLO11n on a still image, then a webcam, then RTSP.
  - **Week 2**: ROI filtering, smoothing, and the reading client with retry and idempotency.
  - **Week 3**: harden the reconnects and calibrate the threshold on real footage.
- **Track B, backend**:
  - **Week 1**: the Clean Architecture skeleton, EF Core and Postgres migrations, `POST /v1/readings` with key auth, and provisioning plus rotation.
  - **Week 2**: the current-status projection, history bucketing, and the SignalR hub.
  - **Week 3**: rate limiting, staleness, unit tests, and a static-analysis cleanup.
- **Track C, client and integration**:
  - **Week 1**: the dashboard shell wired to stubbed data.
  - **Week 2**: live tiles and the history chart against the real backend.
  - **Week 3**: polish, an end-to-end demo run, and buffer for the integration bugs that always show up.

_If time runs short, cut in this order: the stretch alert first, then user accounts, then multi-camera. Never cut smoothing, idempotency, or the staleness fallback. Those three are what make a single-camera demo look trustworthy instead of twitchy._

---

## 14. Challenges

- The live smoothing window lives in the inference service, in memory, and vanishes on restart.
- The occupancy meaning (threshold, staleness) lives in the backend's domain layer.
