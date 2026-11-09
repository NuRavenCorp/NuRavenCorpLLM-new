FROM node:20-alpine AS build
WORKDIR /app
COPY frontend/package*.json ./
RUN npm install
ENV VITE_DISABLE_HTTPS_CERTS=1
# Clear dev-only API URLs so the browser uses window.location.origin
# and routes all requests through the nginx proxy instead of a hardcoded dev port.
ENV VITE_API_URL=
ENV VITE_WS_URL=
COPY frontend/ .
RUN npm run build

FROM nginx:1.27-alpine AS final
COPY docker/client/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 80
