# A read-only git server (git://sample-git/tasks.git) serving samples/tasks, so the sample UI can run tasks with no external repository.
FROM alpine:3
RUN apk add --no-cache git git-daemon
COPY samples/tasks /seed
RUN git config --global user.email sample@example.com && git config --global user.name sample \
    && git init -q -b main /seed && git -C /seed add . && git -C /seed commit -q -m "sample tasks" \
    && mkdir /repos && git clone -q --bare /seed /repos/tasks.git && rm -rf /seed
EXPOSE 9418
CMD ["git", "daemon", "--reuseaddr", "--base-path=/repos", "--export-all", "--verbose", "/repos"]
