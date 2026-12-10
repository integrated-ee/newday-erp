# The web app as static files behind nginx (unprivileged, port 8080). Used by the dev environment in Azure.
# Build context: the repository root (the web app type-checks against contracts/ui-metadata.json):
#   docker build -f web/Dockerfile .      (web/Dockerfile.dockerignore limits the context)
# The API and token service addresses are baked in at build time (Vite env). Without a VITE_OIDC_SCOPE build
# argument the variable is empty, and the web app asks for the scopes the token service advertises (U88).
FROM node:22-alpine AS build
WORKDIR /repo/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY contracts/ /repo/contracts/
COPY web/ ./
ARG VITE_API_BASE_URL
ARG VITE_OIDC_AUTHORITY
ARG VITE_OIDC_SCOPE
ENV VITE_API_BASE_URL=$VITE_API_BASE_URL \
    VITE_OIDC_AUTHORITY=$VITE_OIDC_AUTHORITY \
    VITE_OIDC_SCOPE=$VITE_OIDC_SCOPE
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.29-alpine
# API_ORIGIN (set by the container app) goes into the Content-Security-Policy at startup.
COPY web/nginx/default.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /repo/web/dist /usr/share/nginx/html
# The licence, served next to third-party-licenses.txt, which the build wrote into dist/ (#658).
COPY LICENSE /usr/share/nginx/html/LICENSE.txt
EXPOSE 8080
