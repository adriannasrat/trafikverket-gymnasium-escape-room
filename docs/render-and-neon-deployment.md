# Render and Neon deployment

This runbook publishes the portfolio demo with a free Render web service and a
free Neon PostgreSQL database. Render terminates HTTPS and runs the repository's
Docker image. Neon stores application data and ASP.NET Core data-protection keys,
so administrator sessions remain valid when the free Render instance restarts.

The hosted demo intentionally disables new image uploads because a free Render
service has an ephemeral file system. The four bundled Pixel Hunt images and all
other committed assets remain available.

## 1. Create the Neon database

1. Sign in to Neon and create a project for the escape room.
2. Choose a European region close to Render's Frankfurt region when available.
3. Keep the default production branch and database.
4. Open **Connect**, select the pooled connection, and copy its connection URL.
5. Confirm that the URL ends with `sslmode=require`. The application also enforces
   TLS when it converts this URL to the Npgsql connection format.

Treat the connection URL as a password. Do not paste it into source files,
screenshots, issues, chat messages, or GitHub Actions logs.

## 2. Create the Render service

1. Sign in to Render with the GitHub account that can access the repository.
2. Choose **New > Blueprint** and select this repository.
3. Use `render.yaml` from the repository root and deploy the `main` branch.
4. When Render prompts for secret environment variables, enter:
   - `DATABASE_URL`: the pooled Neon connection URL,
   - `DATABASE_URL_UNPOOLED`: the direct Neon connection URL used for schema
     migrations,
   - `Admin__Username`: a private administrator username,
   - `Admin__Password`: a unique password containing at least 16 characters.
5. Review the Blueprint and create the free web service.

Do not add a Render PostgreSQL database. The Blueprint defines only the web
service because Neon provides the durable database.

The Blueprint configures:

- the free Frankfurt web service and Docker build,
- Render's managed HTTPS/load-balancer headers,
- explicit production host filtering,
- secure authentication and antiforgery cookies,
- HSTS and the application's security headers,
- database-backed data-protection keys,
- pooled application traffic and a direct migration connection,
- demo-only results and 30-day automatic retention,
- disabled image uploads on ephemeral storage,
- `/health/ready` as the deployment health check,
- automatic deployment only after GitHub checks pass.

## 3. Verify the live deployment

Render provides an address ending in `.onrender.com`. The first request after 15
minutes of inactivity can take about a minute while a free service wakes up.

Verify each item before adding the URL to the README:

1. Opening the Render URL uses HTTPS and does not produce a certificate warning.
2. `/health/live` returns a healthy response.
3. `/health/ready` returns a healthy response and therefore confirms database
   connectivity.
4. A player can start a session, complete a game, and see the result in the demo
   leaderboard.
5. Administrator login works at `/admin`.
6. An administration change remains after refreshing the page.
7. Restart the Render service and confirm that administrator login and existing
   results still work. This verifies database-backed data-protection keys.
8. The administration explains that image replacement is unavailable in the
   hosted demo, while the bundled Pixel Hunt images still load in the game.

Never use production credentials in automated screenshots or test recordings.

## 4. Serve the frontend from Vercel

Render Free stops the service after 15 minutes without traffic, and a cold start
takes about a minute. To make the page itself open immediately, the compiled
React application is also deployed to Vercel's free Hobby plan.
[`apps/web/vercel.json`](../apps/web/vercel.json) proxies `/api`, `/health` and
`/uploads` to the Render service, so the browser sees a single origin. The
strict same-site cookies, antiforgery protection and `connect-src 'self'`
policy therefore keep working unchanged.

1. Sign in to Vercel with GitHub and choose **Add New > Project**.
2. Import this repository and set **Root Directory** to `apps/web`.
   Vercel reads the framework, build command and output directory from
   `vercel.json`. No environment variables are needed.
3. Deploy, and use the `*.vercel.app` address as the public demo link.
4. If the Render service name changes, update the three destinations in
   `vercel.json`.

How the start page behaves while Render is asleep:

- The page and its instructions load from Vercel's CDN immediately.
- The page calls `/health/ready`, which wakes Render and Neon. The start
  button stays locked until it answers. After about 2.5 seconds without an
  answer the page shows that the server is starting, with a countdown.
- The server cannot report how long its own start will take, so the countdown
  is an estimate: 50 seconds at first, then the duration of the last measured
  start in the same browser (between 15 and 120 seconds). When the estimate
  runs out before the server answers, the page shows "Nästan klar…".
- If the server has not answered after 150 seconds, the page says so and offers
  a retry button.
- Vercel waits up to 120 seconds for a proxied response, which covers a cold
  start. If starting a session still returns 502, 503 or 504, the page retries
  for up to 150 seconds. A lost connection on the player's side is reported
  immediately, as before.
- API and health responses are sent with `Cache-Control: no-store`, so Vercel
  never caches game state.

The Render blueprint sets `Deployment__FrontendUrl` to the Vercel address. Any
browser page requested directly on the `onrender.com` address, such as `/` or
`/leaderboard`, is then redirected to the same path on Vercel, so the demo has
one public link. `/api`, `/health` and `/uploads` keep answering on Render,
because the Vercel proxy and the health check depend on them. Without this
setting, as in the local event stack, the service serves the React
application itself.

The Render blueprint sets `ReverseProxy__ForwardLimit=2`, so the session-start
and login rate limits use the visitor's address from `X-Forwarded-For` rather
than Vercel's. The Render address stays reachable directly, where a client can
supply its own `X-Forwarded-For` value. This only affects the per-address abuse
limit; the administrator lockout and all game rules are unaffected.

Verify after the first Vercel deployment:

1. The Vercel address opens immediately, including deep links such as
   `/leaderboard`, and a full page reload on `/admin`.
2. Administrator login works on the Vercel address and survives a reload,
   which confirms that cookies pass through the proxy.
3. After Render has been idle for more than 15 minutes, the start page shows
   the server-starting message and a session can be started once it disappears.
4. Six quick session starts from one network are rate limited, while another
   network can still start a session.

## 5. Keep the service awake with an uptime ping

An external monitor that requests the Render service every 10 minutes stops it
from going to sleep. Any free HTTP monitor works, for example
[RenderPing](https://renderping.amudhanmohan.in/) or UptimeRobot.

- Ping `https://trafikverket-gymnasium-escape-room.onrender.com/health/live`
  directly, not the Vercel address, so Vercel usage is not affected.
- Use `/health/live` rather than `/health/ready`. It does not touch the
  database, so Neon can still scale to zero and save its free compute hours.
- Use an interval below 15 minutes; 10 minutes is enough.
- One service running all month uses about 744 of Render's 750 free instance
  hours, so this works only while no other free Render service runs on the
  same account.

The ping is a convenience, not a guarantee: free monitors have no service
level, and Render can restart or suspend free services. The wake-up handling on
the start page covers the moments when the service is asleep anyway.

## 6. Update and release

Render watches `main`. A push to another branch does not change the live site.
After a pull request is merged into `main`, Render waits for the linked GitHub
checks to pass and then deploys the new commit automatically.

After the live verification succeeds:

1. add the public URL to the README,
2. rerun the launch smoke checks,
3. review the prepared release notes,
4. create tag and GitHub release `v1.0.0` only after explicit approval.

## Operational limitations

This is a hobby/portfolio deployment, not an event production environment.
Render Free sleeps when idle and its local file system is not durable. The
physical event configuration remains the local Docker stack with image uploads,
event-only results, and the documented volume backup/restore procedure.

Keep an independent database export before important changes. The repository's
Docker volume backup scripts apply to the local/VPS stack; they do not run against
Neon automatically.
