{{- define "support.fullname" -}}
{{- printf "%s-support" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "support.gcHeapHardLimitPercentHex" -}}
{{- printf "0x%X" (int .Values.global.gcHeapHardLimitPercent) -}}
{{- end -}}
