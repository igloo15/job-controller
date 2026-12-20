# A tiny git server for trying JobController: serves a repository seeded from docs/examples and accepts pushes,
# so you can edit tasks and watch the app pick the change up. NO AUTHENTICATION: local testing only.
# Build context: the repository root.
FROM alpine:3.21
RUN apk add --no-cache git git-daemon
COPY docs/examples/tasks/ /seed/tasks/
COPY docker/git-server-entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh
VOLUME /repos
EXPOSE 9418
ENTRYPOINT ["/entrypoint.sh"]
