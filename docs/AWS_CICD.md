# AWS CI/CD for the demo instance

The public GitHub repository uses GitHub-hosted runners to build and test pull requests and pushes. Only a successful push to `main` publishes a container image to GHCR. Pull requests do not publish or deploy. The EC2 instance can poll the public package; GitHub Actions does not need SSH or AWS credentials.

Do not enable automatic deployment until the current code is reviewed, pushed, CI is green, and the GHCR package can be pulled anonymously. Packages may initially be private; making a package public exposes the image contents. This repository is already public, but do not include secrets, databases, or private data in images.

## Production constraints

* This is a single-instance demo. Deployments briefly stop the current web container. Never run two web containers against the same database: the current store loads and rewrites shared state.
* Docker environment variables contain the RDS connection string and are visible to privileged Docker users. The deploy script copies them to a root-only temporary file and deletes it on exit. Prefer a proper secret manager and limited-access runtime for production.
* The deployment health check only verifies the local login page returns a successful HTTP response. After deployment, test login, registration, database reads, analytics, and WebSocket/game behavior separately.
* A stopped previous container is retained for manual inspection. Failed new containers are retained too; storage grows until an operator reviews and removes unneeded containers and images.
* A container rollback does not undo database changes or schema migrations. Back up and test database compatibility before deploying. Never automatically restore a database to roll back the app.
* The hostname is based on an auto-assigned EC2 address, which can change when the instance is stopped and started. A stable address and DNS name require separate configuration and may incur fees.

## Activate after the first successful publish

1. Inspect the Actions run on GitHub and ensure its build/test and publish jobs succeeded. In GitHub Packages, verify the image is intended to be public, then make it public if required. On EC2, check anonymous access with `sudo docker pull ghcr.io/trangiakhanh27122005/tictactoang:main`. A failed pull must be resolved before installation.
2. Transfer this directory's `deploy/aws` files from the reviewed commit to the EC2 user's private directory. Run `bash -n deploy-image.sh` on EC2 before installation.
3. Install `deploy-image.sh` as root-owned `/usr/local/sbin/tictactoang-deploy` mode 0755 and the `.service` and `.timer` files as root-owned files in `/etc/systemd/system/`. Run `sudo systemctl daemon-reload`.
4. Run `sudo /usr/local/sbin/tictactoang-deploy` once, inspect its result, and test the website. Only then enable the timer with `sudo systemctl enable --now tictactoang-deploy.timer`.
5. Inspect `sudo systemctl list-timers tictactoang-deploy.timer` and `sudo journalctl -u tictactoang-deploy.service -n 50 --no-pager`. Never share Docker inspect output or connection-string values.

To pause updates without stopping the site, run `sudo systemctl disable --now tictactoang-deploy.timer`. An EC2 administrator can inspect retained rollback containers using `sudo docker ps -a`. Rollback may require application downtime and does not revert the database.

The EC2 deploy script is intentionally tied to the currently observed container name, loopback port, CA mount, and Data Protection volume. It verifies expected mounts and stops on mismatch; review it before using it on another host.
