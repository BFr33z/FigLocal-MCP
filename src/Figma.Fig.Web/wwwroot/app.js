let docId = null;

const uploadForm = document.getElementById('uploadForm');
const fileInput = document.getElementById('fileInput');
const summary = document.getElementById('summary');
const nodePre = document.getElementById('node');
const depthInput = document.getElementById('depthInput');
const childrenInput = document.getElementById('childrenInput');
const reloadButton = document.getElementById('reloadButton');
const searchInput = document.getElementById('searchInput');

uploadForm.addEventListener('submit', async event => {
  event.preventDefault();
  const file = fileInput.files[0];
  if (!file) return;
  const form = new FormData();
  form.append('file', file);
  await loadFromResponse(fetch('/api/fig', { method: 'POST', body: form }));
});

reloadButton.addEventListener('click', () => loadTree());

searchInput.addEventListener('input', () => {
  $('#tree').jstree(true)?.search(searchInput.value);
});

async function loadFromResponse(responsePromise) {
  try {
    nodePre.textContent = 'Loading...';
    const data = await read(await responsePromise);
    docId = data.id;
    summary.textContent = `${data.fileName || data.name} | nodes=${data.nodeCount ?? data.nodes} assets=${data.assetCount ?? data.assets} schema=${data.schemaDefinitionCount ?? data.schemaDefinitionCount}`;
    await loadTree();
    nodePre.textContent = 'Select a node.';
  } catch (error) {
    nodePre.textContent = error.message;
  }
}

async function loadTree() {
  if (!docId) return;
  const params = new URLSearchParams();
  if (depthInput.value !== '') params.set('maxDepth', depthInput.value);
  if (childrenInput.value !== '') params.set('maxChildren', childrenInput.value);
  const roots = await api(`/api/fig/${docId}/tree?${params}`);
  const data = roots.map(toJsTree);

  $('#tree').jstree('destroy');
  $('#tree').jstree({
    core: { data },
    plugins: ['search', 'wholerow']
  }).on('select_node.jstree', async (_, event) => {
    const id = event.node.id;
    const detail = await api(`/api/fig/${docId}/nodes/${encodeURIComponent(id)}`);
    nodePre.textContent = JSON.stringify(detail, null, 2);
  });
}

function toJsTree(node) {
  return {
    id: node.id,
    text: `${node.type || node.t} ${node.name || node.n || '(unnamed)'} [${node.id}] (${node.childCount ?? node.c})`,
    children: (node.children || node.ch || []).map(toJsTree)
  };
}

async function api(url) {
  return read(await fetch(url));
}

async function read(response) {
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || `HTTP ${response.status}`);
  return data;
}
