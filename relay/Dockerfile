# Build context: repository root (Coolify: base directory "/", Dockerfile "/relay/Dockerfile")

# 1) Guest web page (React, same design system as the car UI)
FROM node:22-alpine AS guest-ui
WORKDIR /ui
COPY ui/package.json ui/package-lock.json ./
RUN npm ci
COPY ui/ ./
RUN npm run build:guest && mv dist/guest/guest.html dist/guest/index.html

# 2) Relay server
FROM node:22-alpine
ENV NODE_ENV=production \
    PORT=3000 \
    PUBLIC_DIR=/app/public
WORKDIR /app
COPY relay/package.json relay/package-lock.json ./
RUN npm ci --omit=dev
COPY relay/server.mjs ./
COPY --from=guest-ui /ui/dist/guest ./public
USER node
EXPOSE 3000
HEALTHCHECK --interval=30s --timeout=3s --start-period=10s CMD wget -qO- http://127.0.0.1:3000/healthz >/dev/null || exit 1
CMD ["node", "server.mjs"]
