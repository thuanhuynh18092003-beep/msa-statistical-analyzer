// TASK-036 (ADR-005): mã của Pages/Studies/_StudyForm.cshtml (form tạo/sửa Study), trước đây là script nội tuyến.
(() => {
 const type=document.getElementById('studyType'), method=document.getElementById('analysisMethod');
 const refresh=(changed) => {
  for(const option of method.options) { const owner=option.dataset.studyType; if(owner) { option.hidden=owner!==type.value; option.disabled=owner!==type.value; } }
  if(changed) { const first=[...method.options].find(option=>option.dataset.studyType===type.value); if(first) method.value=first.value; }
 };
 type.addEventListener('change',()=>refresh(true)); refresh(false);

 // TASK-030 LIM-014: hiện tích N và báo lỗi giới hạn GR&R trước khi gửi (tiện cho người dùng; máy chủ vẫn kiểm lại).
 const hint=document.getElementById('grr-limits-hint'), form=hint.closest('form'), d=hint.dataset, s=form.dataset;
 const fields=['Input_NumberOfParts','Input_NumberOfAppraisers','Input_NumberOfTrials'].map(id=>document.getElementById(id));
 const value=input => /^\s*-?\d+\s*$/.test(input.value) ? Number(input.value) : NaN;
 const fmt=n => n.toLocaleString('vi-VN');
 const line=(text, css) => { const p=document.createElement('div'); p.className=css; p.textContent=text; return p; };
 // BUG-024: khoảng data-val-range của ba trường kích thước giống máy chủ: GR&R dùng giới hạn và thông điệp E-LIM-*
 // (SPEC-GRR-LIMITS §3.1); AR&R, hoặc GR&R giữ nguyên loại/a/b/r đã lưu (LIM-025), dùng khoảng [Range] chung.
 // Trước khi jQuery unobtrusive phân tích form (DOM ready) chỉ cần đổi thuộc tính; sau đó cập nhật luật của validator.
 const syncRanges=grrLimits => {
  const jq=window.jQuery, validator=jq && jq.validator ? jq(form).data('validator') : undefined, k=grrLimits ? 'grr' : 'common';
  for(const input of fields) {
   const min=input.getAttribute('data-range-'+k+'-min'), max=input.getAttribute('data-range-'+k+'-max'), msg=input.getAttribute('data-range-'+k+'-msg');
   if(input.getAttribute('data-val-range-min')===min && input.getAttribute('data-val-range-max')===max && input.getAttribute('data-val-range')===msg) continue;
   input.setAttribute('data-val-range-min', min); input.setAttribute('data-val-range-max', max); input.setAttribute('data-val-range', msg);
   if(!validator) continue;
   jq(input).rules('add', { range:[Number(min), Number(max)], messages:{ range:msg } });
   if(input.classList.contains('input-validation-error')) validator.element(input);
  }
 };
 const check=() => {
  hint.replaceChildren();
  const [a,b,r]=fields.map(value), errors=[];
  const keeps=s.storedType===type.value && Number(s.storedParts)===a && Number(s.storedAppraisers)===b && Number(s.storedTrials)===r;
  syncRanges(type.value==='Grr' && !keeps);
  if(type.value!=='Grr') { hint.hidden=true; return []; }
  const known=[a,b,r].every(x=>Number.isInteger(x) && x>=1), total=known ? a*b*r : NaN;
  if(!keeps) {
   if(!(a>=Number(d.minParts) && a<=Number(d.maxParts))) errors.push(d.partsMessage);
   if(!(b>=Number(d.minAppraisers) && b<=Number(d.maxAppraisers))) errors.push(d.appraisersMessage);
   if(!(r>=Number(d.minTrials) && r<=Number(d.maxTrials))) errors.push(d.trialsMessage);
   if(known && total>Number(d.maxTotal)) errors.push('Tổng số dòng đo = '+a+' × '+b+' × '+r+' = '+fmt(total)+' vượt giới hạn '+fmt(Number(d.maxTotal))+' dòng của nghiên cứu GR&R. Hãy giảm số chi tiết, số người đánh giá hoặc số lần thử.');
  }
  if(known) hint.append(line('Tổng số dòng đo: '+a+' × '+b+' × '+r+' = '+fmt(total)+' (tối đa '+fmt(Number(d.maxTotal))+' dòng cho GR&R).', 'small text-muted'));
  for(const error of errors) hint.append(line(error, 'text-danger'));
  if(!errors.length && !keeps && known && (a<Number(d.recommendedParts) || b<Number(d.recommendedAppraisers) || r<Number(d.recommendedTrials)))
   hint.append(line(d.recommendedMessage, 'alert alert-info py-2 mt-2 mb-0'));
  hint.hidden=!hint.childElementCount;
  return errors;
 };
 for(const input of [type, ...fields]) { input.addEventListener('input', check); input.addEventListener('change', check); }
 form.addEventListener('submit', event => {
  if(!check().length) return;
  event.preventDefault();
  hint.scrollIntoView({block:'center'});
 });
 check();
})();
