<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { addComment, deleteComment, getComments, type ListingComment } from '@/api/fix'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import { formatDateTime } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Team comments under a listing's findings (architecture §5, step 4): notes such as "owner confirmed
 * it is for rent". They never change the listing or a decision. Agents and up write; viewers read.
 */
const props = defineProps<{ listingId: string }>()
const { t, locale } = useI18n()
const auth = useAuthStore()

const comments = ref<ListingComment[]>([])
const body = ref('')
const busy = ref(false)
const errorKey = ref<string | null>(null)

async function load() {
  errorKey.value = null
  try {
    comments.value = await getComments(props.listingId)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  }
}

watch(() => props.listingId, load, { immediate: true })

async function send() {
  const text = body.value.trim()
  if (!text || busy.value) return
  busy.value = true
  errorKey.value = null
  try {
    comments.value = [...comments.value, await addComment(props.listingId, text)]
    body.value = ''
  } catch (error) {
    errorKey.value = fieldErrorKeys(error).body ?? errorMessageKey(error)
  } finally {
    busy.value = false
  }
}

async function remove(id: string) {
  busy.value = true
  errorKey.value = null
  try {
    await deleteComment(id)
    comments.value = comments.value.filter((c) => c.id !== id)
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <section class="card comments" data-test="comments">
    <h3>{{ t('fix.comments.title') }}</h3>
    <p v-if="comments.length === 0" class="muted small" data-test="no-comments">
      {{ t('fix.comments.none') }}
    </p>
    <ul v-else class="items">
      <li v-for="c in comments" :key="c.id" :data-test="`comment-${c.id}`">
        <div class="row small">
          <strong>{{ c.authorName ?? t('fix.comments.someone') }}</strong>
          <span class="muted">· {{ formatDateTime(c.createdAt, locale) }}</span>
          <span class="spacer"></span>
          <button
            v-if="c.canDelete && auth.canReview"
            type="button"
            class="btn btn-small btn-danger"
            :disabled="busy"
            data-test="delete-comment"
            @click="remove(c.id)"
          >
            {{ t('fix.comments.delete') }}
          </button>
        </div>
        <p class="body" dir="auto">{{ c.body }}</p>
      </li>
    </ul>
    <form v-if="auth.canReview" class="composer" @submit.prevent="send">
      <input
        v-model="body"
        class="input"
        maxlength="1000"
        dir="auto"
        :placeholder="t('fix.comments.placeholder')"
        :aria-label="t('fix.comments.placeholder')"
        data-test="comment-input"
      />
      <button
        type="submit"
        class="btn btn-primary"
        :disabled="busy || !body.trim()"
        :aria-label="t('fix.comments.send')"
        data-test="comment-send"
      >
        <AppIcon name="arrow" small flip />
      </button>
    </form>
    <p v-if="errorKey" class="banner banner-bad small" role="alert">{{ t(errorKey) }}</p>
  </section>
</template>

<style scoped>
.comments {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

h3 {
  margin: 0;
  font-size: 16px;
}

.items {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.items li {
  padding-block-end: 10px;
  border-block-end: 1px solid var(--line2);
}

.row {
  gap: 6px;
  align-items: center;
}

.body {
  margin: 4px 0 0;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.composer {
  display: flex;
  gap: 8px;
}

.composer .input {
  flex: 1;
  min-inline-size: 0;
}
</style>
