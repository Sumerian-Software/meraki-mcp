{{/*
Expand the name of the chart.
*/}}
{{- define "meraki-mcp.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" }}
{{- end }}

{{/*
Create a default fully qualified app name.
*/}}
{{- define "meraki-mcp.fullname" -}}
{{- if .Values.fullnameOverride }}
{{- .Values.fullnameOverride | trunc 63 | trimSuffix "-" }}
{{- else }}
{{- $name := default .Chart.Name .Values.nameOverride }}
{{- if contains $name .Release.Name }}
{{- .Release.Name | trunc 63 | trimSuffix "-" }}
{{- else }}
{{- printf "%s-%s" .Release.Name $name | trunc 63 | trimSuffix "-" }}
{{- end }}
{{- end }}
{{- end }}

{{/*
Create chart name and version as used by the chart label.
*/}}
{{- define "meraki-mcp.chart" -}}
{{- printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" }}
{{- end }}

{{/*
Container image reference. Prefer image.digest (sha256:...) in production;
falls back to repository:tag or Chart.AppVersion when digest is unset.
*/}}
{{- define "meraki-mcp.image" -}}
{{- if .Values.image.digest -}}
{{- printf "%s@%s" .Values.image.repository .Values.image.digest -}}
{{- else -}}
{{- printf "%s:%s" .Values.image.repository (.Values.image.tag | default .Chart.AppVersion) -}}
{{- end -}}
{{- end -}}

{{/*
Common labels
*/}}
{{- define "meraki-mcp.labels" -}}
helm.sh/chart: {{ include "meraki-mcp.chart" . }}
{{ include "meraki-mcp.selectorLabels" . }}
{{- if .Chart.AppVersion }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
{{- end }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end }}

{{/*
Selector labels
*/}}
{{- define "meraki-mcp.selectorLabels" -}}
app.kubernetes.io/name: {{ include "meraki-mcp.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end }}

{{/*
Create the name of the service account to use
*/}}
{{- define "meraki-mcp.serviceAccountName" -}}
{{- if .Values.serviceAccount.create }}
{{- default (include "meraki-mcp.fullname" .) .Values.serviceAccount.name }}
{{- else }}
{{- default "default" .Values.serviceAccount.name }}
{{- end }}
{{- end }}

{{/*
Whether the pod needs a redis connection.
*/}}
{{- define "meraki-mcp.usesRedis" -}}
{{- if or (eq .Values.meraki.tokenStore.backend "redis") (eq .Values.meraki.cache.mode "redis") }}true{{ end }}
{{- end }}

{{/*
Secrets mounted as files under /app/secrets, as a YAML list of
{env, secret, key, file, direct}. direct entries set env to the file path;
the rest set env_FILE.
*/}}
{{- define "meraki-mcp.secretFiles" -}}
{{- $chartSecret := printf "%s-secret" (include "meraki-mcp.fullname" .) }}
{{- $t := .Values.meraki }}
{{- $files := list }}
{{- if include "meraki-mcp.usesRedis" . }}
{{- if $t.redis.existingSecret }}
{{- $files = append $files (dict "env" "MERAKI_REDIS_CONNECTION" "secret" $t.redis.existingSecret "key" $t.redis.existingSecretKey "file" "meraki_redis_connection") }}
{{- else if or $t.redis.connection $t.redisConnection }}
{{- $files = append $files (dict "env" "MERAKI_REDIS_CONNECTION" "secret" $chartSecret "key" "meraki_redis_connection" "file" "meraki_redis_connection") }}
{{- end }}
{{- end }}
{{- if .Values.dcrInitialAccessToken }}
{{- $files = append $files (dict "env" "MCP_DCR_INITIAL_ACCESS_TOKEN" "secret" $chartSecret "key" "mcp_dcr_initial_access_token" "file" "mcp_dcr_initial_access_token") }}
{{- end }}
{{- if $t.webhook.existingSecret }}
{{- $files = append $files (dict "env" "MERAKI_WEBHOOK_SECRET" "secret" $t.webhook.existingSecret "key" $t.webhook.existingSecretKey "file" "meraki_webhook_secret") }}
{{- else if $t.webhook.secret }}
{{- $files = append $files (dict "env" "MERAKI_WEBHOOK_SECRET" "secret" $chartSecret "key" "meraki_webhook_secret" "file" "meraki_webhook_secret") }}
{{- end }}
{{- if $t.dataProtection.secret.existingSecret }}
{{- $files = append $files (dict "env" "MERAKI_DPKEY_SECRET" "secret" $t.dataProtection.secret.existingSecret "key" $t.dataProtection.secret.existingSecretKey "file" "dpkey_secret") }}
{{- else if not (or $t.dataProtection.certificate.existingSecret $t.dataProtection.unencrypted) }}
{{- fail "meraki.dataProtection.secret.existingSecret (or dataProtection.certificate.existingSecret) is required: the server refuses to start with an unencrypted key ring" }}
{{- end }}
{{- with $t.dataProtection.certificate }}
{{- if .existingSecret }}
{{- $files = append $files (dict "env" "MERAKI_DPKEY_CERT_FILE" "secret" .existingSecret "key" .certKey "file" "dpkey_cert.pfx" "direct" true) }}
{{- if .passwordKey }}
{{- $files = append $files (dict "env" "MERAKI_DPKEY_CERT_PASSWORD" "secret" .existingSecret "key" .passwordKey "file" "dpkey_cert_password") }}
{{- end }}
{{- end }}
{{- end }}
{{- toYaml $files }}
{{- end }}

{{/*
TCP port of the Meraki API, from meraki.url.
*/}}
{{- define "meraki-mcp.apiPort" -}}
{{- $u := urlParse (required "meraki.url is required" .Values.meraki.url) }}
{{- $parts := splitList ":" $u.host }}
{{- if gt (len $parts) 1 }}{{ last $parts }}{{ else if eq $u.scheme "http" }}80{{ else }}443{{ end }}
{{- end }}
