<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import {
  getSettings,
  getTeam,
  updateSettings,
  type AreaRule,
  type AssistantSettings,
  type TeamMember,
} from '@/api/assistant'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import InfoTip from '@/core/components/InfoTip.vue'

/** Assistant settings (docs/assistant-plan.md, step 5): how BaytReel words its replies, who gets leads. */
const { t } = useI18n()

const loading = ref(true)
const errorKey = ref<string | null>(null)
const team = ref<TeamMember[]>([])

// Replies and routing.
const busy = ref(false)
const saved = ref(false)
const fieldErrors = ref<Record<string, string>>({})
const form = ref({
  greeting: '',
  signoff: '',
  assistantName: '',
  handoffEn: '',
  handoffAr: '',
  roundRobin: false,
})
// For now leads go only to the agent whose code is in the REF. Set to true to show area rules and "share the rest evenly"
// again (their saved values are kept and still sent on save; the API has a matching flag, LeadRouter.ExtraRouting).
const EXTRA_ROUTING = false
const areas = ref<{ area: string; userId: string }[]>([])

function showSettings(s: AssistantSettings) {
  form.value = {
    greeting: s.greeting ?? '',
    signoff: s.signoff ?? '',
    assistantName: s.assistantName ?? '',
    handoffEn: s.handoffEn ?? '',
    handoffAr: s.handoffAr ?? '',
    roundRobin: s.roundRobin,
  }
  areas.value = s.areaRules.map((r) => ({ ...r }))
}

async function saveSettings() {
  busy.value = true
  saved.value = false
  errorKey.value = null
  fieldErrors.value = {}
  try {
    const f = form.value
    showSettings(
      await updateSettings({
        greeting: f.greeting || null,
        signoff: f.signoff || null,
        assistantName: f.assistantName || null,
        handoffEn: f.handoffEn || null,
        handoffAr: f.handoffAr || null,
        areaRules: areas.value.filter((a) => a.area.trim() && a.userId) as AreaRule[],
        roundRobin: f.roundRobin,
      }),
    )
    saved.value = true
  } catch (e) {
    fieldErrors.value = fieldErrorKeys(e)
    if (!Object.keys(fieldErrors.value).length) errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  try {
    const [s, members] = await Promise.all([getSettings(), getTeam()])
    team.value = members
    showSettings(s)
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <section class="settings">
    <p v-if="errorKey" class="error" role="alert" data-test="settings-error">{{ t(errorKey) }}</p>
    <p v-if="loading" class="muted">…</p>
    <template v-else>
      <form class="card form" data-test="settings-form" @submit.prevent="saveSettings">
        <h3>{{ t('assistant.settings.replies.title') }}</h3>
        <div class="field">
          <label for="s-name">{{ t('assistant.settings.replies.assistantName') }} <InfoTip :text="t('assistant.settings.replies.assistantNameHint')" /></label>
          <input id="s-name" v-model="form.assistantName" class="input" dir="auto" maxlength="40" placeholder="Nour" data-test="settings-assistant-name" />
          <p v-if="fieldErrors.assistantName" class="error">{{ t(fieldErrors.assistantName) }}</p>
        </div>
        <div class="field">
          <label for="s-greeting">{{ t('assistant.settings.replies.greeting') }}</label>
          <input id="s-greeting" v-model="form.greeting" class="input" dir="auto" />
          <p v-if="fieldErrors.greeting" class="error">{{ t(fieldErrors.greeting) }}</p>
        </div>
        <div class="field">
          <label for="s-signoff">{{ t('assistant.settings.replies.signoff') }}</label>
          <input id="s-signoff" v-model="form.signoff" class="input" dir="auto" />
          <p v-if="fieldErrors.signoff" class="error">{{ t(fieldErrors.signoff) }}</p>
        </div>

        <h3>{{ t('assistant.settings.messages.title') }} <InfoTip :text="t('assistant.settings.messages.hint')" /></h3>
        <div class="field">
          <label for="s-hand-en">{{ t('assistant.settings.messages.handoffEn') }}</label>
          <textarea id="s-hand-en" v-model="form.handoffEn" class="input" rows="2" dir="auto" />
        </div>
        <div class="field">
          <label for="s-hand-ar">{{ t('assistant.settings.messages.handoffAr') }}</label>
          <textarea id="s-hand-ar" v-model="form.handoffAr" class="input" rows="2" dir="auto" />
        </div>

        <template v-if="EXTRA_ROUTING">
        <h3>{{ t('assistant.settings.routing.title') }}</h3>
        <div v-for="(a, i) in areas" :key="`a${i}`" class="rule">
          <input v-model="a.area" class="input" dir="auto" :aria-label="t('assistant.settings.routing.area')" :placeholder="t('assistant.settings.routing.area')" />
          <select v-model="a.userId" class="input" :aria-label="t('assistant.settings.routing.person')">
            <option v-for="m in team" :key="m.userId" :value="m.userId">{{ m.name }}</option>
          </select>
          <button type="button" class="btn btn-danger" @click="areas.splice(i, 1)">{{ t('assistant.settings.routing.remove') }}</button>
        </div>
        <button type="button" class="btn btn-primary" data-test="add-area" @click="areas.push({ area: '', userId: team[0]?.userId ?? '' })">
          {{ t('assistant.settings.routing.addArea') }}
        </button>
        <p v-if="fieldErrors.areaRules" class="error">{{ t(fieldErrors.areaRules) }}</p>

        <label class="check">
          <input v-model="form.roundRobin" type="checkbox" />
          <span>{{ t('assistant.settings.routing.roundRobin') }}</span>
        </label>
        </template>

        <button type="submit" class="btn btn-primary" :disabled="busy" data-test="settings-save">
          {{ t('assistant.settings.save') }}
        </button>
        <p v-if="saved" class="muted" role="status" data-test="settings-saved">{{ t('assistant.settings.saved') }}</p>
      </form>
    </template>
  </section>
</template>

<style scoped>
.settings {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.form {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.form h3 {
  margin: 8px 0 0;
}

.actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.check {
  display: flex;
  align-items: center;
  gap: 8px;
}

.rule {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.rule select {
  flex: 1;
  min-inline-size: 140px;
}

.checklist {
  margin: 0;
  padding: 0;
  list-style: none;
}

.small {
  font-size: 13px;
}
</style>
