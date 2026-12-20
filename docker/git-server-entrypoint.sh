#!/bin/sh
set -eu

REPO=/repos/tasks.git

# Seed once. An existing volume keeps whatever you pushed to it.
if [ ! -d "$REPO" ]; then
  echo "Seeding $REPO from the example tasks"
  git init --quiet --bare -b main "$REPO"
  work=$(mktemp -d)
  git init --quiet -b main "$work"
  cp -r /seed/tasks "$work/tasks"
  cd "$work"
  git add -A
  git -c user.name=seed -c user.email=seed@example.com commit --quiet -m "Example tasks"
  git push --quiet "$REPO" main
fi

# receive-pack lets you `git push` without credentials; fine for a local sandbox, never for anything shared.
exec git daemon --reuseaddr --base-path=/repos --export-all --enable=receive-pack --informative-errors --verbose /repos
