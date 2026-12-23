# Deploy dSecure on a VPS with Docker

Needed: a Linux VPS (2 CPU, 4 GB RAM recommended; the first build is heavy), a domain name, and SMTP credentials.

## 1. Point the domain at the server
At your DNS provider, create an **A record** (for example `monitor.example.com`) with the VPS IP address.

## 2. Prepare the server
```bash
ssh root@YOUR_VPS_IP
curl -fsSL https://get.docker.com | sh
apt-get install -y git
ufw allow OpenSSH && ufw allow 80 && ufw allow 443 && ufw enable
```
With less than 4 GB RAM, add swap first:
```bash
fallocate -l 4G /swapfile && chmod 600 /swapfile && mkswap /swapfile && swapon /swapfile
echo '/swapfile none swap sw 0 0' >> /etc/fstab
```

## 3. Get the code and configure it
```bash
git clone https://github.com/kuldeepXbyte/monitor.git /opt/dsecure
cd /opt/dsecure
cp .env.prod.example .env
chmod 600 .env
openssl rand -hex 32   # run twice: POSTGRES_PASSWORD and JWT_KEY
nano .env
```

## 4. Start
```bash
docker compose -f docker-compose.yml -f docker-compose.prod.yml --profile full up -d --build
```
Check: `https://your-domain/health` answers `Healthy`. Then sign in with the super admin account and enable MFA under
Settings → Security (the admin console requires it).

## Update to a new version
```bash
cd /opt/dsecure && git pull
docker compose -f docker-compose.yml -f docker-compose.prod.yml --profile full up -d --build
```
Database changes are applied when the API starts. Take a backup first.

## Back up (run daily, and copy the file off the server)
```bash
docker compose -f docker-compose.yml -f docker-compose.prod.yml exec -T postgres pg_dump -U dsecure dsecure | gzip > backup-$(date +%F).sql.gz
```
The backup holds the encryption keys for notification-channel URLs, so store it as a secret.

## If something is wrong
```bash
docker compose -f docker-compose.yml -f docker-compose.prod.yml --profile full ps
docker compose -f docker-compose.yml -f docker-compose.prod.yml --profile full logs --tail 100 api caddy
```
- **No certificate:** the DNS record does not point at the VPS yet, or ports 80/443 are closed (also check your provider's firewall).
- **No emails:** check the `SMTP_*` values, then run the start command again; queued emails are sent.
- **Never** run `docker compose down -v`: `-v` deletes the database.
