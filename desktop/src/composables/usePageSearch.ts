import { computed, type WritableComputedRef } from 'vue'
import { useAppStore } from '../stores/app'
import type { PageSearchKey } from '../types'

/// 搜索词存入应用 store，页面切走再回来时仍保留当前筛选。
export function usePageSearch(key: PageSearchKey): WritableComputedRef<string> {
  const store = useAppStore()
  return computed({
    get: () => store.searchTerms[key],
    set: (value: string) => { store.searchTerms[key] = value },
  })
}
