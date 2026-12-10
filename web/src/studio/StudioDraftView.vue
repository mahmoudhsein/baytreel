<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useRoute, useRouter, RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  approveDraft,
  getDraft,
  rejectDraft,
  releaseDraft,
  removePhoto,
  updateDraft,
  type Draft,
  type DraftEdit,
} from '@/api/studio'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'

/**
 * A draft listing next to the note it came from (architecture §6.1). Staff edit, approve or reject.
 * Facts the note doesn't state stay empty and marked; approval waits for the required ones.
 */
const { t, te } = useI18n()
const route = useRoute()
const router = useRouter()
const id = String(route.params.id)

const draft = ref<Draft | null>(null)
const loading = ref(true)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const busy = ref(false)
const saved = ref(false)
const language = ref<'en' | 'ar'>('en')

interface Form {
  title: string
  titleAr: string
  dealType: string
  category: string
  location: string
  price: string
  bedrooms: string
  bathrooms: string
  size: string
  floor: string
  payment: string
  descriptionEn: string
  descriptionAr: string
}
const form = reactive<Form>({
  title: '',
  titleAr: '',
  dealType: '',
  category: '',
  location: '',
  price: '',
  bedrooms: '',
  bathrooms: '',
  size: '',
  floor: '',
  payment: '',
  descriptionEn: '',
  descriptionAr: '',
})

const text = (v: unknown) => (v === undefined || v === null ? '' : String(v))

function fill(d: Draft) {
  draft.value = d
  form.title = text(d.title)
  form.titleAr = text(d.titleAr)
  form.dealType = text(d.dealType)
  form.category = text(d.category)
  form.location = text(d.location)
  form.price = text(d.priceAmount)
  form.bedrooms = text(d.attributes.bedrooms)
  form.bathrooms = text(d.attributes.bathrooms)
  form.size = text(d.attributes.size_sqm)
  form.floor = text(d.attributes.floor)
  form.payment = text(d.attributes.payment_terms)
  form.descriptionEn = text(d.descriptionEn)
  form.descriptionAr = text(d.descriptionAr)
}

const writerMessage = computed(() => {
  const code = draft.value?.writerError ?? ''
  return te(`studio.draft.${code}`) ? t(`studio.draft.${code}`) : t('studio.draft.writerFailed')
})
/** A draft can be corrected before and after it is approved; an approved one keeps its required facts. */
const editable = computed(() => draft.value?.status === 'to_review' || draft.value?.status === 'approved')
const approved = computed(() => draft.value?.status === 'approved')
const writing = computed(() => draft.value?.status === 'writing')
/** Required facts empty in the form right now (the server checks what is saved). */
const missing = computed(() => {
  const empty: string[] = []
  if (!form.dealType) empty.push('deal_type')
  if (!form.category.trim()) empty.push('category')
  if (!form.location.trim()) empty.push('location')
  if (!form.price.trim()) empty.push('price_amount')
  return empty
})
const missingText = computed(() =>
  t('studio.draft.missing', {
    fields: missing.value.map((f) => t(`studio.draft.fields.${f}`)).join(t('studio.draft.separator')),
  }),
)

function toEdit(): DraftEdit {
  const attributes: Draft['attributes'] = { ...draft.value?.attributes }
  const numbers: [string, string][] = [
    ['bedrooms', form.bedrooms],
    ['bathrooms', form.bathrooms],
    ['size_sqm', form.size],
    ['floor', form.floor],
  ]
  for (const [name, value] of numbers) {
    if (value.trim() === '') delete attributes[name]
    else attributes[name] = Number(value)
  }
  if (form.payment.trim()) attributes.payment_terms = form.payment.trim()
  else delete attributes.payment_terms
  const price = form.price.trim() === '' ? null : Number(form.price.replace(/,/g, ''))
  return {
    title: form.title || null,
    titleAr: form.titleAr || null,
    dealType: form.dealType || null,
    category: form.category || null,
    location: form.location || null,
    priceAmount: price,
    attributes,
    descriptionEn: form.descriptionEn || null,
    descriptionAr: form.descriptionAr || null,
  }
}

async function run<T>(work: () => Promise<T>): Promise<T | undefined> {
  errorKey.value = null
  fieldErrors.value = {}
  busy.value = true
  try {
    return await work()
  } catch (e) {
    fieldErrors.value = fieldErrorKeys(e)
    if (Object.keys(fieldErrors.value).length === 0) errorKey.value = errorMessageKey(e)
    return undefined
  } finally {
    busy.value = false
  }
}

async function save() {
  const result = await run(() => updateDraft(id, toEdit()))
  if (result) {
    fill(result)
    saved.value = true
  }
}

async function approve() {
  const result = await run(async () => {
    await updateDraft(id, toEdit())
    return approveDraft(id)
  })
  if (result) fill(result)
}

async function reject() {
  const result = await run(() => rejectDraft(id))
  if (result) await router.push({ name: 'studio-drafts' })
}

async function release() {
  const result = await run(() => releaseDraft(id))
  if (result) {
    loading.value = true
    clearTimeout(timer)
    await load()
  }
}

async function dropPhoto(photoId: string) {
  const done = await run(() => removePhoto(photoId).then(() => true))
  if (done && draft.value) {
    draft.value = { ...draft.value, photos: draft.value.photos.filter((p) => p.id !== photoId) }
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
/** The note is read in the background; check again until the draft is ready. */
async function load() {
  try {
    const d = await getDraft(id)
    // Keep checking while the note is being written.
    if (d.status === 'writing') {
      draft.value = d
      timer = setTimeout(load, 2000)
    } else {
      fill(d)
    }
  } catch (e) {
    errorKey.value = errorMessageKey(e)
  } finally {
    loading.value = false
  }
}

onMounted(load)
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <section class="draft">
    <RouterLink :to="{ name: 'studio-drafts' }" class="back" data-test="draft-back">
      <AppIcon name="back" small flip />{{ t('studio.draft.back') }}
    </RouterLink>
    <p v-if="errorKey && !draft" class="error-text" role="alert" data-test="draft-load-error">
      {{ t(errorKey) }}
    </p>
    <p v-else-if="loading" class="muted">…</p>
    <div v-else-if="draft" class="split">
      <div class="card source">
        <b>{{ t('studio.draft.noteLabel') }}</b>
        <span class="untrusted"><AppIcon name="shield" small />{{ t('studio.draft.noteBadge') }}</span>
        <blockquote v-if="draft.note" dir="auto" data-test="draft-note">{{ draft.note }}</blockquote>
        <template v-if="draft.voiceNote">
          <b>{{ t('studio.draft.voiceNote') }}</b>
          <audio :src="draft.voiceNote.url" controls data-test="draft-audio"></audio>
          <template v-if="draft.transcript">
            <span class="untrusted"><AppIcon name="shield" small />{{ t('studio.draft.noteBadgeVoice') }}</span>
            <blockquote dir="auto" data-test="draft-transcript">{{ draft.transcript }}</blockquote>
          </template>
        </template>
        <template v-if="draft.photos.length">
          <b>{{ t('studio.draft.photos') }}</b>
          <ul class="photos" data-test="draft-photos">
            <li v-for="p in draft.photos" :key="p.id" class="photo">
              <img :src="p.url" alt="" />
              <button
                v-if="editable"
                type="button"
                class="x"
                :aria-label="t('studio.draft.removePhoto')"
                data-test="draft-photo-remove"
                @click="dropPhoto(p.id)"
              >×</button>
            </li>
          </ul>
        </template>
      </div>

      <div class="edit">
        <p v-if="writing" class="banner banner-sea" data-test="draft-writing">
          <AppIcon name="clock" />{{ t('studio.draft.writing') }}
        </p>
        <template v-else>
          <p v-if="draft.status === 'approved'" class="banner banner-ok" data-test="draft-approved">
            <AppIcon name="check" />{{ t('studio.draft.approved') }}
          </p>
          <RouterLink
            v-if="draft.status === 'approved'"
            :to="{ name: 'studio-post-new', params: { draftId: draft.id } }"
            class="btn"
            data-test="draft-make-post"
          >
            <AppIcon name="image" small />{{ t('studio.social.make') }}
          </RouterLink>
          <p v-else-if="draft.status === 'rejected'" class="banner" data-test="draft-rejected">
            {{ t('studio.draft.rejected') }}
          </p>
          <div v-else-if="draft.status === 'held'" class="card stack" data-test="draft-held">
            <p class="banner"><AppIcon name="alert" />{{ t('studio.draft.held', { from: draft.senderEmail ?? '' }) }}</p>
            <p v-if="errorKey" class="error-text" role="alert" data-test="draft-error">{{ t(errorKey) }}</p>
            <div class="actions">
              <button type="button" class="btn btn-danger" :disabled="busy" data-test="draft-discard" @click="reject">{{ t('studio.draft.discard') }}</button>
              <span class="grow"></span>
              <button type="button" class="btn btn-primary" :disabled="busy" data-test="draft-release" @click="release">{{ t('studio.draft.release') }}</button>
            </div>
          </div>
          <template v-else>
            <p v-if="draft.writerFailed" class="banner" data-test="draft-writer-failed">
              <AppIcon name="alert" />{{ writerMessage }}
            </p>
            <details v-if="draft.writerDetail" class="muted small" data-test="draft-writer-detail">
              <summary>{{ t('studio.draft.details') }}</summary>
              <bdi dir="ltr">{{ draft.writerDetail }}</bdi>
            </details>
            <p v-if="missing.length" class="banner" data-test="draft-missing">
              <AppIcon name="alert" />{{ missingText }}
            </p>
          </template>

          <form v-if="draft.status !== 'held'" class="card stack" novalidate data-test="draft-form" @submit.prevent="save">
            <fieldset class="stack" :disabled="!editable || busy">
              <div class="form-grid">
                <div class="field">
                  <label for="dealType">{{ t('studio.draft.dealType') }}</label>
                  <select id="dealType" v-model="form.dealType" class="input" data-test="f-dealType">
                    <option value="">{{ t('studio.draft.choose') }}</option>
                    <option value="sale">{{ t('studio.draft.sale') }}</option>
                    <option value="rent">{{ t('studio.draft.rent') }}</option>
                  </select>
                </div>
                <div class="field">
                  <label for="category">{{ t('studio.draft.category') }}</label>
                  <input id="category" v-model="form.category" class="input" :placeholder="t('studio.draft.notInNote')" :class="{ empty: !form.category }" data-test="f-category" />
                </div>
                <div class="field">
                  <label for="location">{{ t('studio.draft.location') }}</label>
                  <input id="location" v-model="form.location" class="input" :placeholder="t('studio.draft.notInNote')" :class="{ empty: !form.location }" data-test="f-location" />
                </div>
                <div class="field">
                  <label for="price">{{ t('studio.draft.price') }}</label>
                  <input id="price" v-model="form.price" class="input" dir="ltr" inputmode="numeric" :placeholder="t('studio.draft.notInNote')" :class="{ empty: !form.price }" :aria-invalid="fieldErrors.priceAmount ? 'true' : undefined" data-test="f-price" />
                  <p v-if="fieldErrors.priceAmount" class="error-text">{{ t(fieldErrors.priceAmount) }}</p>
                </div>
                <div class="field">
                  <label for="bedrooms">{{ t('studio.draft.bedrooms') }}</label>
                  <input id="bedrooms" v-model="form.bedrooms" class="input" dir="ltr" inputmode="numeric" :placeholder="t('studio.draft.notInNote')" data-test="f-bedrooms" />
                </div>
                <div class="field">
                  <label for="bathrooms">{{ t('studio.draft.bathrooms') }}</label>
                  <input id="bathrooms" v-model="form.bathrooms" class="input" dir="ltr" inputmode="numeric" :placeholder="t('studio.draft.notInNote')" data-test="f-bathrooms" />
                </div>
                <div class="field">
                  <label for="size">{{ t('studio.draft.size') }}</label>
                  <input id="size" v-model="form.size" class="input" dir="ltr" inputmode="numeric" :placeholder="t('studio.draft.notInNote')" data-test="f-size" />
                </div>
                <div class="field">
                  <label for="floor">{{ t('studio.draft.floor') }}</label>
                  <input id="floor" v-model="form.floor" class="input" dir="ltr" inputmode="numeric" :placeholder="t('studio.draft.notInNote')" data-test="f-floor" />
                </div>
                <div class="field wide">
                  <label for="payment">{{ t('studio.draft.payment') }}</label>
                  <input id="payment" v-model="form.payment" class="input" :placeholder="t('studio.draft.notInNote')" data-test="f-payment" />
                </div>
              </div>
              <p v-if="fieldErrors.attributes" class="error-text">{{ t(fieldErrors.attributes) }}</p>

              <nav class="tabs" role="tablist">
                <button type="button" role="tab" class="tab" :aria-selected="language === 'en'" data-test="lang-en" @click="language = 'en'">{{ t('studio.draft.english') }}</button>
                <button type="button" role="tab" class="tab" :aria-selected="language === 'ar'" data-test="lang-ar" @click="language = 'ar'">{{ t('studio.draft.arabic') }}</button>
              </nav>
              <template v-if="language === 'en'">
                <div class="field">
                  <label for="title">{{ t('studio.draft.title_en') }}</label>
                  <input id="title" v-model="form.title" class="input" dir="ltr" data-test="f-title" />
                </div>
                <div class="field">
                  <label for="descEn">{{ t('studio.draft.description') }}</label>
                  <textarea id="descEn" v-model="form.descriptionEn" class="input" dir="ltr" data-test="f-descEn"></textarea>
                </div>
              </template>
              <template v-else>
                <div class="field">
                  <label for="titleAr">{{ t('studio.draft.title_ar') }}</label>
                  <input id="titleAr" v-model="form.titleAr" class="input" dir="rtl" data-test="f-titleAr" />
                </div>
                <div class="field">
                  <label for="descAr">{{ t('studio.draft.description') }}</label>
                  <textarea id="descAr" v-model="form.descriptionAr" class="input" dir="rtl" data-test="f-descAr"></textarea>
                </div>
              </template>
            </fieldset>

            <p v-if="errorKey" class="error-text" role="alert" data-test="draft-error">{{ t(errorKey) }}</p>
            <p v-if="saved && !errorKey" class="notice" data-test="draft-saved">{{ t('studio.draft.saved') }}</p>
            <p v-if="approved" class="muted small" data-test="draft-approved-hint">{{ t('studio.draft.approvedHint') }}</p>
            <div v-if="editable" class="actions">
              <button v-if="!approved" type="button" class="btn btn-danger" :disabled="busy" data-test="draft-reject" @click="reject">{{ t('studio.draft.reject') }}</button>
              <span class="grow"></span>
              <button type="submit" class="btn" :class="{ 'btn-primary': approved }" :disabled="busy || (approved && missing.length > 0)" data-test="draft-save">{{ t('studio.draft.save') }}</button>
              <button v-if="!approved" type="button" class="btn btn-primary" :disabled="busy || missing.length > 0" data-test="draft-approve" @click="approve">
                <AppIcon name="check" small />{{ t('studio.draft.approve') }}
              </button>
            </div>
          </form>
        </template>
      </div>
    </div>
  </section>
</template>

<style scoped>
.draft {
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.back {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: var(--sea);
  text-decoration: none;
}

.split {
  display: grid;
  gap: 14px;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 22rem), 1fr));
  align-items: start;
}

.source,
.edit {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.untrusted {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  color: var(--soft);
  font-size: 13px;
}

blockquote {
  margin: 0;
  padding: 10px 12px;
  border-inline-start: 3px solid var(--line);
  background: var(--bg);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

fieldset {
  min-inline-size: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.photos {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.photo {
  position: relative;
  display: grid;
  place-items: center;
  inline-size: 96px;
  block-size: 76px;
  overflow: hidden;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
  background: var(--bg);
}

.photo img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.x {
  position: absolute;
  inset-block-start: 2px;
  inset-inline-end: 2px;
  inline-size: 22px;
  block-size: 22px;
  border: 0;
  border-radius: 50%;
  background: color-mix(in srgb, var(--ink) 70%, transparent);
  color: #fff;
  line-height: 1;
  cursor: pointer;
}

.wide {
  grid-column: 1 / -1;
}

/* A fact the note didn't give is hatched so it stands out (product design). */
.input.empty {
  background-image: repeating-linear-gradient(
    135deg,
    transparent 0 6px,
    color-mix(in srgb, var(--amber) 12%, transparent) 6px 12px
  );
}

.actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.grow {
  flex: 1;
}
</style>
