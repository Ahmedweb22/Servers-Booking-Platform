As the Principal Performance Architect & Load Testing Specialist, I have analyzed the provided code and database schema to identify potential performance bottlenecks and have authored a k6 load test script to validate the system's performance under various loads.

---

## k6 Load Test Script: `k6_loadtest.js`

This script is designed to simulate realistic traffic patterns, including ramp-up, sustained stress, and spike tests, against a hypothetical API for server reservations. It includes performance thresholds to ensure the system meets critical response time and error rate objectives.

```javascript
import http from 'k6/http';
import { check, sleep, group } from 'k6';
import { SharedArray } from 'k6/data';
import { uuidv4 } from 'https://jslib.k6.io/uuid/1.2.0/index.js';
import { randomIntBetween } from 'https://jslib.k6.io/util/1.2.0/index.js';

// Base URL for the API. Set via environment variable:
// Example: k6 run -e API_BASE_URL=http://localhost:5000 k6_loadtest.js
const API_BASE_URL = __ENV.API_BASE_URL || 'http://localhost:5000';

// Pre-generate some static data for server specs to simulate realistic choices
const serverSpecs = new SharedArray('serverSpecs', function () {
    return [
        { code: 'SMALL_VM',