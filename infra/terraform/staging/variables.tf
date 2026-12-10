variable "name" {
  description = "Prefix for every staging resource."
  type        = string
  default     = "venueflow-staging"

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{2,40}$", var.name))
    error_message = "name: lower-case letters, digits and dashes, 3–41 characters."
  }
}

variable "domain" {
  description = "Public host name of the staging web app (DNS CNAME to the web service)."
  type        = string

  validation {
    condition     = can(regex("^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$", var.domain))
    error_message = "domain must be a bare host name such as staging.example.com."
  }
}

variable "region" {
  description = "Render region for every resource (services reach each other privately only within one region)."
  type        = string
  default     = "frankfurt"
}

variable "image_repository" {
  description = "Registry path the CI image job pushes to, e.g. ghcr.io/<owner>."
  type        = string
}

variable "image_tag" {
  description = "Immutable image tag to deploy (the git commit SHA)."
  type        = string

  validation {
    condition     = can(regex("^[0-9a-f]{40}$", var.image_tag))
    error_message = "image_tag must be a full 40-character commit SHA; mutable tags like latest are refused."
  }
}

variable "registry_username" {
  description = "Registry user for private images; empty for public images."
  type        = string
  default     = ""
}

variable "registry_token" {
  description = "Read-only registry token for private images (TF_VAR_registry_token)."
  type        = string
  default     = ""
  sensitive   = true
}

variable "service_plan" {
  description = "Render instance plan for the services."
  type        = string
  default     = "starter"
}

variable "postgres_plan" {
  description = "Managed PostgreSQL plan (paid plans keep point-in-time recovery backups)."
  type        = string
  default     = "basic_256mb"
}

variable "postgres_version" {
  description = "Managed PostgreSQL major version (CI tests against 17)."
  type        = string
  default     = "17"
}

variable "postgres_disk_gb" {
  description = "Managed PostgreSQL disk size in GB."
  type        = number
  default     = 5
}

variable "postgres_sslmode" {
  description = "PostgreSQL TLS mode for the API (libpq names); the API refuses anything weaker than require outside Development."
  type        = string
  default     = "require"

  validation {
    condition     = contains(["require", "verify-ca", "verify-full"], var.postgres_sslmode)
    error_message = "postgres_sslmode must be require, verify-ca or verify-full."
  }
}

variable "ai_provider" {
  description = "Search-intent model in staging: off (default — the filter form only) or mock. No hosted model yet."
  type        = string
  default     = "off"

  validation {
    condition     = contains(["off", "mock"], var.ai_provider)
    error_message = "ai_provider must be off or mock in staging."
  }
}

variable "ai_daily_call_budget" {
  description = "Model calls allowed per UTC day across all guests (0 = no cap)."
  type        = number
  default     = 500

  validation {
    condition     = var.ai_daily_call_budget >= 0 && var.ai_daily_call_budget <= 100000
    error_message = "ai_daily_call_budget must be between 0 and 100000."
  }
}

variable "operations_interval_seconds" {
  description = "Seconds between worker passes (hold-expiry sweep and outbox relay)."
  type        = number
  default     = 5

  validation {
    condition     = var.operations_interval_seconds >= 1 && var.operations_interval_seconds <= 300
    error_message = "operations_interval_seconds must be between 1 and 300."
  }
}

variable "outbox_max_attempts" {
  description = "Deliveries per outbox event before it is parked as failed."
  type        = number
  default     = 8

  validation {
    condition     = var.outbox_max_attempts >= 1 && var.outbox_max_attempts <= 20
    error_message = "outbox_max_attempts must be between 1 and 20."
  }
}
