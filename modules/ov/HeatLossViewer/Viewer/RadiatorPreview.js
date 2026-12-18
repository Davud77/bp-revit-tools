const radiatorCatalog = JSON.parse($('radiator-catalog').textContent);
const radiatorSettings = {...globalThis.RadiatorSelection.defaults, ...(DATA.ovLibrary?.radiators?.settings || {})};
const radiatorProducts = [...radiatorCatalog.products, ...(DATA.ovLibrary?.radiators?.custom || [])];
const radiatorDetails = $('radiator-room-preview');
const radiatorProgress = $('radiator-progress');
let planWorker, workerUrl, workerInputs, pending = false, workerFailed = false;

function runRadiatorWorker() {
 let options;
 self.onmessage = ({data}) => {
  if (data.options) {
   options = data.options;
   return;
  }
  const {products, radiatorSettings, settings, inputs} = options;
  const plans = data.jobs.map(({room, heat, openings}) =>
   self.RadiatorSelection.select(room, heat, openings, products, radiatorSettings, settings, inputs));
  self.postMessage(plans);
 };
}

function stopRadiatorWorker() {
 if (planWorker) planWorker.terminate();
 if (workerUrl) URL.revokeObjectURL(workerUrl);
 planWorker = workerUrl = undefined;
 pending = false;
}

function showRadiatorError() {
 stopRadiatorWorker();
 workerFailed = true;
 radiatorProgress.textContent = 'Подбор прервался. Выключите и снова включите радиаторы.';
 radiatorProgress.hidden = !$('show-radiators').checked;
 renderRadiatorCard(roomsByKey.get(selectedKey));
}

prepareRadiatorScene = (retry = false) => {
 if (retry) workerFailed = false;
 const enabled = $('show-radiators').checked;
 const slice = enabled ? rooms.filter(visible) : [];
 const activeRoom = radiatorDetails.open ? roomsByKey.get(selectedKey) : null;
 const missing = slice.filter(room => !radiatorPlans.has(room.key));
 const needsCard = activeRoom && !radiatorPlans.has(activeRoom.key);
 if (!missing.length && !needsCard) {
  if (!enabled || pending) stopRadiatorWorker();
  radiatorProgress.hidden = true;
  workerFailed = false;
  return;
 }
 if (workerFailed) {
  radiatorProgress.hidden = !enabled;
  return;
 }
 radiatorProgress.hidden = !missing.length;
 radiatorProgress.textContent = `Подбор радиаторов · ${slice.length - missing.length} / ${slice.length}`;
 if (pending) return;
 if (!planWorker) {
  try {
   const source = $('radiator-engine').textContent + '\n(' + runRadiatorWorker.toString() + ')();';
   workerUrl = URL.createObjectURL(new Blob([source], {type:'text/javascript'}));
   const worker = planWorker = new Worker(workerUrl);
   worker.onmessage = ({data}) => {
    if (worker !== planWorker) return;
    pending = false;
    for (const plan of data) radiatorPlans.set(plan.roomKey, plan);
    if (data.some(plan => plan.roomKey === selectedKey)) renderRadiatorCard(roomsByKey.get(selectedKey));
    if ($('show-radiators').checked) updateRadiatorLayer();
    prepareRadiatorScene();
   };
   worker.onerror = event => {
    event.preventDefault();
    if (worker === planWorker) showRadiatorError();
   };
   workerInputs = currentThermalOverrides();
   worker.postMessage({options:{products:radiatorProducts, radiatorSettings, settings, inputs:workerInputs}});
  } catch {
   showRadiatorError();
   return;
  }
 }
 if (needsCard) {
  const index = missing.indexOf(activeRoom);
  if (index >= 0) missing.splice(index, 1);
  missing.unshift(activeRoom);
 }
 const jobs = missing.slice(0, 24).map(({key, name, levelKey, baseElevation, height, polygons, surfaces}) => {
  const heat = results.get(key);
  const walls = (surfaces || []).filter(surface => globalThis.RadiatorSelection.eligibleWall(surface, workerInputs))
   .map(({key, kind, hostKey, exposure, grossArea, normal, point, boundsMin, boundsMax, triangles}) =>
    ({key, kind, hostKey, exposure, grossArea, normal, point, boundsMin, boundsMax, triangles}));
  return {room:{key, name, levelKey, baseElevation, height, polygons, surfaces:walls},
   heat:{total:heat?.total, status:heat?.status}, openings:openingsByRoom.get(key) || []};
 });
 pending = true;
 try {
  planWorker.postMessage({jobs});
 } catch {
  showRadiatorError();
 }
};

function recalculateRadiators() {
 stopRadiatorWorker();
 workerFailed = false;
 radiatorPlans = new Map();
 renderRadiatorCard(roomsByKey.get(selectedKey));
}

function renderRadiatorCard(room) {
 if (!radiatorDetails.open) return;
 const plan = room && radiatorPlans.get(room.key);
 $('rad-preview-devices').replaceChildren();
 $('rad-preview-state').textContent = plan
  ? `${plan.reason || plan.status} · Требуется ${watts(plan.required)} / подобрано ${watts(plan.installed)}. Настройки — в Revit: ОВ → Библиотека → Радиаторы.`
  : room ? (workerFailed ? 'Подбор прервался. Закройте и снова откройте раздел.' : 'Подбор радиаторов…')
   : 'Выберите помещение. Настройки подбора находятся в Revit: ОВ → Библиотека → Радиаторы.';
 for (const device of plan?.devices || []) {
  const row = document.createElement('tr');
  for (const value of [device.product.model, watts(device.power), device.windowKey ? 'Под окном' : 'Наружная стена']) cell(row, value);
  $('rad-preview-devices').append(row);
 }
}

radiatorDetails.addEventListener('toggle', () => {
 if (radiatorDetails.open) workerFailed = false;
 renderRadiatorCard(roomsByKey.get(selectedKey));
 prepareRadiatorScene();
});
