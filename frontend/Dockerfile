FROM node:20-alpine AS build
WORKDIR /app

COPY package*.json ./
RUN npm install

# Clear dev-only API URLs so the browser uses window.location.origin
# and routes all requests through the nginx proxy to the backend service.
ENV VITE_API_URL=
ENV VITE_WS_URL=
COPY . .
RUN npm run build

FROM nginx:alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html

EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
