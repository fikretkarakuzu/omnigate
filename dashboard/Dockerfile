# Build context: this directory.
FROM node:24-alpine AS build
WORKDIR /dashboard
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
RUN npm run build

FROM nginxinc/nginx-unprivileged:stable-alpine
# Where the API is reached from inside the container.
ENV OMNIGATE_API_URL=http://api:8080
# Makes the image's entrypoint fill NGINX_LOCAL_RESOLVERS, which the template uses.
ENV NGINX_ENTRYPOINT_LOCAL_RESOLVERS=1
COPY nginx.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /dashboard/dist /usr/share/nginx/html
EXPOSE 8080
