# Plans the staging stack against mocked providers: no cloud account or
# credentials needed, so CI runs it on every change (`terraform test`).

mock_provider "render" {
  mock_resource "render_postgres" {
    defaults = {
      connection_info = {
        internal_connection_string = "postgresql://venueflow:dbsecret@dpg-staging-a/venueflow"
      }
    }
  }
  mock_resource "render_keyvalue" {
    defaults = {
      connection_info = {
        internal_connection_string = "redis://red-staging:6379"
      }
    }
  }
  mock_resource "render_private_service" {
    defaults = {
      slug = "venueflow-staging-api"
    }
  }
}

mock_provider "random" {
  mock_resource "random_password" {
    defaults = {
      result = "generateddemopassword0123456789ab"
    }
  }
}

variables {
  domain           = "staging.venueflow.example"
  image_repository = "ghcr.io/example"
  image_tag        = "766de7aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
}

run "wires_the_services_together" {
  command = apply

  assert {
    condition     = render_private_service.api.env_vars["DATABASE_URL"].value == "postgresql://venueflow:dbsecret@dpg-staging-a/venueflow" && render_private_service.api.env_vars["POSTGRES_SSLMODE"].value == "require"
    error_message = "the API must use the managed PostgreSQL private connection string over TLS"
  }
  assert {
    condition     = render_private_service.api.env_vars["REDIS_URL"].value == "redis://red-staging:6379"
    error_message = "the API must use the managed Key Value instance"
  }
  assert {
    condition     = render_private_service.api.env_vars["ASPNETCORE_ENVIRONMENT"].value == "Staging" && render_private_service.api.env_vars["Deployment__TrustedProxyHops"].value == "2"
    error_message = "the API must run as Staging behind two trusted proxy hops (edge + web proxy)"
  }
  assert {
    condition     = render_private_service.api.pre_deploy_command == "dotnet VenueFlow.Api.dll migrate"
    error_message = "migrations must run before each API release"
  }
  assert {
    condition     = render_private_service.api.env_vars["Operations__IntervalSeconds"].value == "0" && render_background_worker.worker.env_vars["Operations__IntervalSeconds"].value == "5"
    error_message = "only the worker runs the hold sweep and outbox relay"
  }
  assert {
    condition     = render_background_worker.worker.start_command == "dotnet VenueFlow.Api.dll worker" && render_background_worker.worker.runtime_source.image.image_url == render_private_service.api.runtime_source.image.image_url
    error_message = "the worker runs the API image with the worker command"
  }
  assert {
    condition     = render_background_worker.worker.env_vars["DATABASE_URL"] == render_private_service.api.env_vars["DATABASE_URL"] && render_background_worker.worker.env_vars["POSTGRES_SSLMODE"] == render_private_service.api.env_vars["POSTGRES_SSLMODE"]
    error_message = "the worker must use the API's database settings"
  }
  assert {
    condition     = length(render_private_service.api.env_vars["Demo__Password"].value) >= 16
    error_message = "the demo password must be generated and long enough for the API's staging checks"
  }
  assert {
    condition     = render_private_service.api.env_vars["Ai__Provider"].value == "off"
    error_message = "staging starts with the model switched off"
  }
  assert {
    condition     = render_web_service.web.env_vars["API_URL"].value == "http://venueflow-staging-api:8080" && render_web_service.web.health_check_path == "/healthz"
    error_message = "the web service must proxy /api/ to the API on the private network"
  }
  assert {
    condition     = contains([for d in render_web_service.web.custom_domains : d.name], "staging.venueflow.example")
    error_message = "the web service must serve the staging domain"
  }
  assert {
    condition     = length(render_postgres.main.ip_allow_list) == 0 && length(render_keyvalue.redis.ip_allow_list) == 0
    error_message = "PostgreSQL and Key Value must refuse connections from outside Render"
  }
  assert {
    condition     = render_private_service.api.runtime_source.image.tag == var.image_tag && render_background_worker.worker.runtime_source.image.tag == var.image_tag && render_web_service.web.runtime_source.image.tag == var.image_tag
    error_message = "every service must run the same commit"
  }
  assert {
    condition     = length(render_registry_credential.images) == 0 && render_web_service.web.runtime_source.image.registry_credential_id == null
    error_message = "public images need no registry credential"
  }
}

run "private_images_use_a_registry_credential" {
  command = plan

  variables {
    registry_username = "example"
    registry_token    = "read-only-token"
  }

  assert {
    condition     = length(render_registry_credential.images) == 1
    error_message = "a registry user creates one credential"
  }
}

run "mock_model_can_be_chosen" {
  command = plan

  variables {
    ai_provider = "mock"
  }

  assert {
    condition     = render_private_service.api.env_vars["Ai__Provider"].value == "mock"
    error_message = "ai_provider=mock reaches the API"
  }
}

run "refuses_a_hosted_model" {
  command = plan

  variables {
    ai_provider = "hosted"
  }

  expect_failures = [var.ai_provider]
}

run "refuses_mutable_image_tags" {
  command = plan

  variables {
    image_tag = "latest"
  }

  expect_failures = [var.image_tag]
}

run "refuses_plain_text_database_connections" {
  command = plan

  variables {
    postgres_sslmode = "disable"
  }

  expect_failures = [var.postgres_sslmode]
}

run "refuses_a_worker_that_never_runs" {
  command = plan

  variables {
    operations_interval_seconds = 0
  }

  expect_failures = [var.operations_interval_seconds]
}
