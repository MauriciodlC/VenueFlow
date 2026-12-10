locals {
  web_origin = "https://${var.domain}"

  registry_credential_id = var.registry_username == "" ? null : render_registry_credential.images[0].id

  # Private-network address: a Render service is reachable by its slug.
  api_url = "http://${render_private_service.api.slug}:8080"

  # Shared by the API (and its pre-deploy migration) and the worker, which run
  # the same image. The API refuses to start in Staging with placeholder
  # secrets, an unencrypted database connection or no trusted proxy.
  api_env = {
    ASPNETCORE_ENVIRONMENT = { value = "Staging" }
    DATABASE_URL           = { value = render_postgres.main.connection_info.internal_connection_string }
    POSTGRES_SSLMODE       = { value = var.postgres_sslmode }
    REDIS_URL              = { value = render_keyvalue.redis.connection_info.internal_connection_string }
    # The platform edge plus the web service's /api/ proxy.
    Deployment__TrustedProxyHops = { value = "2" }
    # Only used when someone seeds demo data from a one-off job (docs/ops/staging.md).
    Demo__Password                = { value = random_password.demo_password.result }
    Ai__Provider                  = { value = var.ai_provider }
    Ai__DailyCallBudget           = { value = tostring(var.ai_daily_call_budget) }
    Operations__IntervalSeconds   = { value = tostring(var.operations_interval_seconds) }
    Operations__OutboxMaxAttempts = { value = tostring(var.outbox_max_attempts) }
  }
}

resource "render_project" "main" {
  name = var.name
  environments = {
    staging = {
      name             = "staging"
      protected_status = "unprotected"
      network_isolated = true
    }
  }
}

# --- Data -------------------------------------------------------------------

# Source of truth for capacity, holds and bookings.
resource "render_postgres" "main" {
  name           = "${var.name}-postgres"
  region         = var.region
  plan           = var.postgres_plan
  version        = var.postgres_version
  disk_size_gb   = var.postgres_disk_gb
  database_name  = "venueflow"
  database_user  = "venueflow"
  environment_id = render_project.main.environments["staging"].id
  # No access from outside Render: only the services on the private network.
  ip_allow_list = []
}

# Advisory cache only (availability is always decided in PostgreSQL), so
# evicting old keys under memory pressure is fine.
resource "render_keyvalue" "redis" {
  name              = "${var.name}-redis"
  region            = var.region
  plan              = "starter"
  max_memory_policy = "allkeys_lru"
  environment_id    = render_project.main.environments["staging"].id
  ip_allow_list     = []
}

# --- Secrets ----------------------------------------------------------------

resource "random_password" "demo_password" {
  length  = 32
  special = false
}

resource "render_registry_credential" "images" {
  count      = var.registry_username == "" ? 0 : 1
  name       = "${var.name}-registry"
  registry   = "GITHUB"
  username   = var.registry_username
  auth_token = var.registry_token
}

# --- Services ---------------------------------------------------------------

# Private: browsers reach it only through the web service's /api/ proxy, so the
# SameSite=Strict session cookie stays on one origin. The operations timer is
# off here; the worker below runs it.
resource "render_private_service" "api" {
  name           = "${var.name}-api"
  region         = var.region
  plan           = var.service_plan
  num_instances  = 1
  environment_id = render_project.main.environments["staging"].id
  # A failed migration stops the release before any new code serves traffic.
  pre_deploy_command         = "dotnet VenueFlow.Api.dll migrate"
  max_shutdown_delay_seconds = 30

  runtime_source = {
    image = {
      image_url              = "${var.image_repository}/venueflow-api"
      tag                    = var.image_tag
      registry_credential_id = local.registry_credential_id
    }
  }

  env_vars = merge(local.api_env, {
    Operations__IntervalSeconds = { value = "0" }
  })
}

# Hold-expiry sweep and outbox relay. Batches are claimed with SKIP LOCKED, so
# a second instance would be safe, but one is enough for staging.
resource "render_background_worker" "worker" {
  name           = "${var.name}-worker"
  region         = var.region
  plan           = var.service_plan
  num_instances  = 1
  environment_id = render_project.main.environments["staging"].id
  start_command  = "dotnet VenueFlow.Api.dll worker"
  # The worker waits up to 25 s for an in-flight batch to commit.
  max_shutdown_delay_seconds = 30

  runtime_source = {
    image = {
      image_url              = "${var.image_repository}/venueflow-api"
      tag                    = var.image_tag
      registry_credential_id = local.registry_credential_id
    }
  }

  env_vars = local.api_env

  depends_on = [render_private_service.api]
}

# Public, HTTPS only: Render terminates TLS for the custom domain and
# redirects plain HTTP.
resource "render_web_service" "web" {
  name              = "${var.name}-web"
  region            = var.region
  plan              = var.service_plan
  num_instances     = 1
  environment_id    = render_project.main.environments["staging"].id
  health_check_path = "/healthz"

  runtime_source = {
    image = {
      image_url              = "${var.image_repository}/venueflow-web"
      tag                    = var.image_tag
      registry_credential_id = local.registry_credential_id
    }
  }

  custom_domains = [{ name = var.domain }]

  env_vars = {
    PORT    = { value = "8080" }
    API_URL = { value = local.api_url }
  }

  depends_on = [render_private_service.api]
}
