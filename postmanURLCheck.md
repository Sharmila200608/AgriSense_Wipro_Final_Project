-- No token needed

Method	URL	Expect
GET	http://localhost:5100/api/public/stats	200 counts
GET	http://localhost:5101/health	200 (Auth)
GET	http://localhost:5102/health	200 (Field)
GET	http://localhost:5103/health	200 (Sensor)
GET	http://localhost:5104/health	200 (Advisory)
POST	http://localhost:5100/api/auth/login	200 with token
POST	http://localhost:5100/api/auth/register {"fullName":"Test","email":"t1@x.com","password":"Test@12345"}	201, or 409 if the email exists





-- With token

Method	URL	Expect
GET	http://localhost:5100/api/auth/me	200 {id, email, role}
GET	http://localhost:5100/api/auth/users	200 list (admin token). Farmer 403
GET	http://localhost:5100/api/farms	200
GET	http://localhost:5100/api/farms/1	200 or 404
GET	http://localhost:5100/api/farms/check-name?name=Green Acres	200 true or false
POST	http://localhost:5100/api/farms {"name":"Green Acres","location":"Coimbatore","totalAreaAcres":10}	201. Duplicate name 409
DELETE	http://localhost:5100/api/farms/{id}	204. Has fields 409
GET	http://localhost:5100/api/fields	200
GET	http://localhost:5100/api/fields?q=north	200
GET	http://localhost:5100/api/fields/summary	200
GET	http://localhost:5100/api/fields/1/report	200 or 404
POST	http://localhost:5100/api/fields {"farmId":1,"name":"Plot A","areaAcres":3,"cropIds":[1]}	201 (farmer or admin only)
DELETE	http://localhost:5100/api/fields/{id}	204. Has history 409
GET	http://localhost:5100/api/crops	200 (send twice: X-Cache MISS then HIT)
POST	http://localhost:5100/api/crops {"name":"Cotton","category":"Fibre","growingDays":160}	201 (agronomist or admin token). Farmer 403
GET	http://localhost:5100/api/soiltests?fieldId=1	200
POST	http://localhost:5100/api/soiltests {"fieldId":1,"sampleDate":"2026-12-01","pH":6.4,"nitrogenKgHa":200,"phosphorusKgHa":15,"potassiumKgHa":150,"moisturePercent":18}	201. pH 15 gives 400
GET	http://localhost:5100/api/activities	200
GET	http://localhost:5100/api/activities/export	200 CSV download
POST	http://localhost:5100/api/activities {"fieldId":1,"type":"Irrigation","date":"2026-12-02","quantity":20,"unit":"mm","notes":"Drip"}	201
GET	http://localhost:5100/api/yield	200
GET	http://localhost:5100/api/yield/report	200
POST	http://localhost:5100/api/yield {"fieldId":1,"harvestDate":"2026-11-30","quantityKg":500,"notes":"First cut"}	201
GET	http://localhost:5100/api/weather?fieldId=1	200
GET	http://localhost:5100/api/weather/template	200 CSV
POST	http://localhost:5100/api/weather/import (Body → form-data → key file → weather_sample.csv)	200/201 with counts
GET	http://localhost:5100/api/weather/imports	200 (admin token). Farmer 403
GET	http://localhost:5100/api/advisories	200
GET	http://localhost:5100/api/advisories?lang=ta	200 with Tamil text
POST	http://localhost:5100/api/advisories/1/review {"approve":true}	200 (agronomist or admin token). Farmer 403
GET	http://localhost:5100/api/agent/guides	200
POST	http://localhost:5100/api/agent/recommend {"fieldId":1,"question":"Should I irrigate this week?"}


