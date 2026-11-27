{{/*
Полное имя релиза с ограничением 63 символа по правилам Kubernetes DNS-меток.
*/}}
{{- define "inventory.fullname" -}}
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
Общие стандартные метки Kubernetes + Helm.
*/}}
{{- define "inventory.labels" -}}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" }}
app.kubernetes.io/part-of: productsflow
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- if .Chart.AppVersion }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
{{- end }}
{{- end }}

{{/*
Формирование полного имени Docker-образа из global.imageRegistry + repository + global.imageTag.
*/}}
{{- define "inventory.image" -}}
{{- printf "%s/%s:%s" .root.Values.global.imageRegistry .repository .root.Values.global.imageTag -}}
{{- end }}

{{/*
Конвертация десятичного global.gcHeapHardLimitPercent (например 75) в hex-формат для DOTNET_GCHeapHardLimitPercent (0x4B).
*/}}
{{- define "inventory.gcHeapHardLimitPercentHex" -}}
{{- printf "0x%X" (int .Values.global.gcHeapHardLimitPercent) -}}
{{- end }}
