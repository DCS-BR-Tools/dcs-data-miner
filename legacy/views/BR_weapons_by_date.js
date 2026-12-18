const pipeline = [[
  {
    '$set': {
      'decade': {
        '$multiply': [
          {
            '$floor': {
              '$divide': [
                '$year', 10
              ]
            }
          }, 10
        ]
      }
    }
  }, {
    '$unwind': {
      'path': '$clsids', 
      'preserveNullAndEmptyArrays': false
    }
  }, {
    '$project': {
      'clsid': '$clsids', 
      'decade': 1
    }
  }
]]

module.exports = {
  pipeline,
  collection: "WeaponsByDate",
  name: "BR_weapons_by_date",
};
