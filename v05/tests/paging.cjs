// Exercise the actual rendering functions without opening user data or a browser.
const assert = require('node:assert/strict')
const fs = require('node:fs')
const vm = require('node:vm')
const path = require('node:path')
const html = fs.readFileSync(path.join(__dirname, '../Inbox.html'), 'utf8')
const elements = {}
const context = vm.createContext({
  document: { getElementById: id => elements[id] ??= {} },
  window: { chrome: { webview: { addEventListener() {}, postMessage() {} } } },
  assert
})
vm.runInContext(html.split('<script>')[1].split('</script>')[0], context)
vm.runInContext(`
  state = { peers: [{id:'p', label:'peer'}], outbox: [],
    inbox: Array.from({length:205}, (_,i)=>({
      device:'p', id:String(i), name:'item'+i+'.csv', status:'unread',
      source:'peer', created:'2026-12-25 09:00:00', size:10
    })) }
  go(0)
  assert.equal(($('rows').innerHTML.match(/class="filename"/g)||[]).length,100)
  sheet=2
  list()
  assert.equal(($('rows').innerHTML.match(/class="filename"/g)||[]).length,5)
  assert.ok($('rows').innerHTML.includes('openDoc(204)'))
  query='item104.csv'
  list()
  assert.equal(sheet,0)
  assert.ok($('rows').innerHTML.includes('openDoc(104)'))
  go(1)
  assert.equal(($('content').innerHTML.match(/class="card"/g)||[]).length,100)
  sheet=2
  render()
  assert.equal(($('content').innerHTML.match(/class="card"/g)||[]).length,5)
`, context)
console.log('PASS inbox and history pagination, filtering and original row indices')
