output "web_url" {
  description = "Public staging URL (after the DNS CNAME points at web_onrender_url)."
  value       = local.web_origin
}

output "web_onrender_url" {
  description = "Render's own URL of the web service; the CNAME target for var.domain."
  value       = render_web_service.web.url
}

output "postgres_id" {
  description = "Managed PostgreSQL instance (backups and restores in the Render dashboard)."
  value       = render_postgres.main.id
}

output "service_ids" {
  description = "Render service IDs, for deploy hooks, one-off jobs and log lookups."
  value = {
    web    = render_web_service.web.id
    api    = render_private_service.api.id
    worker = render_background_worker.worker.id
  }
}

output "demo_password" {
  description = "Password of the seeded demo accounts (terraform output -raw demo_password)."
  value       = random_password.demo_password.result
  sensitive   = true
}
