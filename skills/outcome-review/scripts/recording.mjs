import { setTimeout as wait } from 'node:timers/promises'

const intervals = {target:300, action:300, field:300, form:800, page:800, prompt:1000, result:1500, end:1000}

// Call this after the visible state has been verified. Observations that started together share one deadline.
export async function dwell(kind, since = performance.now()) {
  if (!Object.hasOwn(intervals, kind) || !Number.isFinite(since)) throw new TypeError('请指定有效的可见时间和操作类型')
  const remaining = intervals[kind] - (performance.now() - since)
  if (remaining > 0) await wait(remaining)
}

export function recordingGuide(page, {role = '', start = performance.now(), cues = true} = {}) {
  const chapters = []
  let previousPoint
  function mark(label, {highlight = false, actor = role} = {}) {
    const seconds = chapters.length ? (performance.now() - start) / 1000 : 0
    chapters.push({seconds, label, role:actor, highlight})
  }
  async function point(target) {
    await target.waitFor({state:'visible'})
    await target.scrollIntoViewIfNeeded()
    const box = await target.boundingBox()
    if (!box) throw new Error('录屏目标当前不可见')
    const center = {x:box.x + box.width/2, y:box.y + box.height/2}
    await page.mouse.move(center.x, center.y, {steps:8})
    if (cues) {
      await target.evaluate((el, from) => {
        const rect = el.getBoundingClientRect()
        const ring = document.createElement('div')
        ring.setAttribute('aria-hidden','true')
        ring.style.cssText = 'all:initial;position:fixed;pointer-events:none;z-index:2147483647;box-sizing:border-box;border-radius:6px;outline:2px solid #01bfb3;box-shadow:0 0 0 4px #09263780;'
        Object.assign(ring.style, {left:rect.left+'px',top:rect.top+'px',width:rect.width+'px',height:rect.height+'px'})
        // A native fullscreen element paints above the rest of the document.
        const layer = document.fullscreenElement || document.body
        layer.append(ring)
        if (from && window === window.top) {
          const pointer = document.createElement('div')
          pointer.setAttribute('aria-hidden','true')
          pointer.style.cssText = 'all:initial;position:fixed;pointer-events:none;z-index:2147483647;left:-5px;top:-5px;width:10px;height:10px;background:#00cebd;border:1px solid #063430;border-radius:50%;'
          const at = (x,y) => 'translate('+x+'px,'+y+'px)'
          layer.append(pointer)
          pointer.animate([{transform:at(from.x,from.y)}, {transform:at(rect.left+rect.width/2,rect.top+rect.height/2)}],
            {duration:200,easing:'ease-out'}).onfinish=()=>pointer.remove()
        }
        const pulse = event => {
          if (!event.composedPath().includes(el)) return
          const dot = document.createElement('div')
          dot.setAttribute('aria-hidden','true')
          dot.style.cssText = 'all:initial;position:fixed;pointer-events:none;z-index:2147483647;border-radius:50%;width:22px;height:22px;border:3px solid #00e6d0;box-shadow:0 0 0 1px #113840;'
          dot.style.left = (event.clientX-14)+'px'
          dot.style.top = (event.clientY-14)+'px'
          layer.append(dot)
          dot.animate([{transform:'scale(.45)'},{transform:'scale(1.6)',opacity:0}],{duration:360}).onfinish=()=>dot.remove()
          ring.remove()
        }
        document.addEventListener('pointerdown',pulse,{once:true,capture:true})
        setTimeout(()=>{
          ring.remove()
          document.removeEventListener('pointerdown',pulse,true)
        },800)
      },previousPoint)
    }
    previousPoint = center
    await dwell('target')
  }
  async function click(target, {ready, kind = 'action'} = {}) {
    await point(target)
    await target.click()
    if (ready) await ready()
    await dwell(kind)
  }
  return {mark, chapters, point, click, dwell}
}
