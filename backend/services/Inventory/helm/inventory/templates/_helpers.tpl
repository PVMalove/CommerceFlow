{{- define "inventory.fullname" -}}
{{- printf "%s-inventory" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "inventory.gcHeapHardLimitPercentHex" -}}
{{- printf "0x%X" (int .Values.global.gcHeapHardLimitPercent) -}}
{{- end -}}
