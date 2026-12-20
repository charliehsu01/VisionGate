// 把輸出結構（JSON Schema）攤平成樹狀欄位清單，給「欄位預覽」用。
// 物件的 properties、陣列的 items 都會往下展開；支援 $ref（#/$defs、#/definitions）與 anyOf / oneOf。

export interface SchemaRow {
  /** 唯一路徑，例如 receipts[].items[].name */
  path: string
  /** 顯示名稱，陣列元素顯示為 name[] */
  name: string
  depth: number
  type: string
  description: string
  required: boolean
  /** 是否有子欄位（可收合） */
  hasChildren: boolean
  /** 祖先路徑，用來判斷是否被收合 */
  ancestors: string[]
}

type Node = {
  type?: string | string[]
  description?: string
  properties?: Record<string, Node>
  required?: string[]
  items?: Node
  enum?: unknown[]
  $ref?: string
  anyOf?: Node[]
  oneOf?: Node[]
  [key: string]: unknown
}

const MAX_DEPTH = 8

export function flattenSchema(root: unknown): SchemaRow[] {
  if (!root || typeof root !== 'object') return []
  const rootNode = root as Node
  const rows: SchemaRow[] = []

  const resolve = (n: Node | undefined, seen: Set<string>): Node | undefined => {
    let node = n
    while (node?.$ref && !seen.has(node.$ref)) {
      seen.add(node.$ref)
      const m = /^#\/(\$defs|definitions)\/(.+)$/.exec(node.$ref)
      const target = m ? (rootNode[m[1]!] as Record<string, Node> | undefined)?.[decodeURIComponent(m[2]!)] : undefined
      if (!target) break
      node = { ...target, description: node.description ?? target.description }
    }
    // anyOf / oneOf：取第一個非 null 的分支當結構，型別顯示全部
    const variants = node?.anyOf ?? node?.oneOf
    if (node && variants?.length && !node.type && !node.properties) {
      const resolved = variants.map((v) => resolve(v, new Set(seen))).filter((v): v is Node => !!v)
      const main = resolved.find((v) => typeName(v) !== 'null') ?? resolved[0]
      if (main) {
        return { ...main, description: node.description ?? main.description, type: resolved.map(typeName).join(' | ') }
      }
    }
    return node
  }

  const typeName = (n: Node | undefined): string => {
    if (!n) return '—'
    const t = Array.isArray(n.type) ? n.type.join(' | ') : (n.type ?? (n.properties ? 'object' : n.enum ? 'enum' : '—'))
    if ((Array.isArray(n.type) ? n.type.includes('array') : n.type === 'array') && n.items) {
      const inner = resolve(n.items, new Set())
      const innerType = inner ? (Array.isArray(inner.type) ? inner.type.join(' | ') : (inner.type ?? (inner.properties ? 'object' : '—'))) : '—'
      return t.replace('array', `array<${innerType}>`)
    }
    return t
  }

  const childrenOf = (n: Node | undefined, seen: Set<string>): { props: Record<string, Node>; required: string[]; viaArray: boolean } | null => {
    const node = resolve(n, seen)
    if (!node) return null
    if (node.properties && Object.keys(node.properties).length) {
      return { props: node.properties, required: node.required ?? [], viaArray: false }
    }
    if (node.items) {
      const item = resolve(node.items, seen)
      if (item?.properties && Object.keys(item.properties).length) {
        return { props: item.properties, required: item.required ?? [], viaArray: true }
      }
      // 陣列的陣列：再往下一層
      if (item?.items) {
        const inner = childrenOf(item, seen)
        if (inner) return { ...inner, viaArray: true }
      }
    }
    return null
  }

  const walk = (props: Record<string, Node>, required: string[], depth: number, prefix: string, ancestors: string[], seen: Set<string>) => {
    for (const [key, raw] of Object.entries(props)) {
      const node = resolve(raw, new Set(seen))
      const path = prefix ? `${prefix}.${key}` : key
      const kids = depth < MAX_DEPTH ? childrenOf(raw, new Set(seen)) : null
      rows.push({
        path,
        name: key,
        depth,
        type: typeName(node),
        description: node?.description ?? '',
        required: required.includes(key),
        hasChildren: !!kids,
        ancestors,
      })
      if (kids) {
        const childPrefix = kids.viaArray ? `${path}[]` : path
        walk(kids.props, kids.required, depth + 1, childPrefix, [...ancestors, path], new Set(seen))
      }
    }
  }

  const top = resolve(rootNode, new Set())
  walk(top?.properties ?? {}, top?.required ?? [], 0, '', [], new Set())
  return rows
}
