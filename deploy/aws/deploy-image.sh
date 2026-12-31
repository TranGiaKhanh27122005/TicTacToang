#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

image='ghcr.io/trangiakhanh27122005/tictactoang:main'
app='tictactoang-web'
cert='/home/ec2-user/tictactoang-import/ca-parts/cert-29.pem'
exec 9>/run/lock/tictactoang-deploy.lock
flock -n 9 || exit 0

# A failed pull leaves the currently running application untouched.
docker pull "$image"
current=$(docker inspect --format '{{.Image}}' "$app")
desired=$(docker image inspect --format '{{.Id}}' "$image")
[[ "$current" != "$desired" ]] || { echo 'Already current.'; exit 0; }

docker port "$app" 8080/tcp | grep -Fxq '127.0.0.1:8080'
docker inspect --format '{{range .Mounts}}{{println .Destination}}{{end}}' "$app" | grep -Fxq '/app/DataProtectionKeys'
docker inspect --format '{{range .Mounts}}{{println .Destination}}{{end}}' "$app" | grep -Fxq '/app/rds-root.pem'
test -r "$cert"

ollama_enabled=0
ollama_args=()
if [[ -f /etc/tictactoang/ollama-enabled ]]; then
  ollama_enabled=1
  [[ "$(docker inspect --format '{{.State.Running}}' ollama-trial)" == 'true' ]]
  [[ "$(docker network inspect --format '{{.Internal}}' tictactoang-llm)" == 'true' ]]
  [[ "$(docker inspect --format '{{if index .NetworkSettings.Networks "tictactoang-llm"}}true{{end}}' ollama-trial)" == 'true' ]]
  curl --fail --silent --show-error --max-time 5 http://127.0.0.1:11434/api/tags >/dev/null
  docker exec ollama-trial ollama show qwen3:1.7b >/dev/null
  ollama_args=(
    --env Ollama__Enabled=true
    --env Ollama__Endpoint=http://ollama-trial:11434
    --env Ollama__Model=qwen3:1.7b
    --env Ollama__TimeoutSeconds=45
  )
fi

envfile=$(mktemp /run/tictactoang-env.XXXXXX)
old="tictactoang-rollback-$(date -u +%Y%m%d%H%M%S)-$$"
failed="tictactoang-failed-$(date -u +%Y%m%d%H%M%S)-$$"
restore=0
cleanup() {
  local status=$?
  if [[ "$restore" == 1 ]]; then
    echo 'Deployment failed; attempting to restore the previous container.' >&2
    if docker inspect "$old" >/dev/null 2>&1; then
      if docker inspect "$app" >/dev/null 2>&1; then
        docker stop -t 20 "$app" >/dev/null 2>&1 || true
        docker rename "$app" "$failed" || true
      fi
      docker rename "$old" "$app" && docker start "$app" >/dev/null || echo 'Rollback failed; manual intervention required.' >&2
    else
      docker start "$app" >/dev/null || echo 'Restart failed; manual intervention required.' >&2
    fi
  fi
  rm -f -- "$envfile"
  exit "$status"
}
trap cleanup EXIT

docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$app" > "$envfile"
docker stop -t 30 "$app" >/dev/null
restore=1
docker rename "$app" "$old"
docker run -d --name "$app" --restart unless-stopped \
  -p 127.0.0.1:8080:8080 --env-file "$envfile" \
  "${ollama_args[@]}" \
  -v "$cert:/app/rds-root.pem:ro" \
  -v tictactoang-dataprotection:/app/DataProtectionKeys \
  "$desired" >/dev/null
if [[ "$ollama_enabled" == 1 ]]; then
  docker network connect tictactoang-llm "$app"
fi

for attempt in {1..24}; do
  status=$(curl --silent --show-error --max-time 5 -o /dev/null -w '%{http_code}' http://127.0.0.1:8080/login 2>/dev/null || true)
  if [[ "$status" == '200' ]]; then
    restore=0
    echo "Deployment healthy; previous container retained as $old."
    exit 0
  fi
  sleep 5
done
echo 'Health check timed out.' >&2
exit 1
