import { createPinia, setActivePinia } from 'pinia'
import { mountWithTooltip } from './helpers/mount'
import { beforeEach, describe, expect, it } from 'vitest'
import RelicsPage from '../src/pages/RelicsPage.vue'
import { useAppStore } from '../src/stores/app'

describe('relic catalog search', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('keeps the search term after switching away and back', async () => {
    const store = useAppStore()
    store.catalog = {
      relics: [
        { id: 'Relic_Core', enumName: 'Relic_Core', name: '能量核心' },
        { id: 'Relic_Armor', enumName: 'Relic_Armor', name: '护甲片' },
      ],
    }
    const first = mountWithTooltip(RelicsPage, {
      global: { stubs: { VirtualCatalogGrid: true } },
    })
    await first.get('input[name="relic-search"]').setValue('能量')
    first.unmount()

    const second = mountWithTooltip(RelicsPage, {
      global: { stubs: { VirtualCatalogGrid: true } },
    })
    expect((second.get('input[name="relic-search"]').element as HTMLInputElement).value).toBe('能量')
    expect(second.text()).toContain('已启用 0 / 1')
    second.unmount()
  })
})
